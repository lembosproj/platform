using System.Text.Json;
using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// What a refresh-only plan found, read from its document (ADR005). From <c>resource_drift</c> it reads each resource
/// whose real object is no longer what the state recorded. Each comes with its values before and after, as Terraform's
/// own output shows them: the whole resource, with the changed attributes named. From <c>prior_state</c>, which is the
/// state as refreshed, it reads every other resource that Terraform manages, as unchanged, with what it holds
/// (<see cref="TerraformStateReader"/>).
/// </summary>
/// <remarks>
/// <b>Sensitive values never leave.</b> The document holds sensitive values too, marked by <c>before_sensitive</c> and
/// <c>after_sensitive</c>. An attribute that is marked there anywhere inside it is named as sensitive, and its value is
/// kept on neither side. This matches Terraform, which prints "(sensitive value)" for it. Values are compared as JSON,
/// so a value written with other spacing or key order is the same.
/// <para>
/// <b>What a rule leaves out is shown and not counted</b> (<see cref="ResourceDriftIgnore"/>). It is compared on
/// neither side, kept on both, and named with its rule. So a reader sees what moved and why it is not drift. A resource
/// whose only differences a rule leaves out is unchanged, and what the state held is kept beside what was found.
/// </para>
/// </remarks>
internal static class TerraformDriftReader
{
    /// <param name="planJson">The saved refresh-only plan as <c>show -json</c> renders it.</param>
    /// <param name="ignores">
    /// The attributes that the module's blueprint version says are not counted. When it is null, no attribute is left
    /// out.
    /// </param>
    /// <param name="readOnly">
    /// Each resource type's read-only attributes (<see cref="TerraformReadOnlyAttributes"/>): shown where they changed,
    /// and not counted. Null where they are not known, which counts every change.
    /// </param>
    /// <returns>What was found, or null for a document that this reader cannot read.</returns>
    public static DriftFindings? Of(
        string? planJson,
        IReadOnlyList<ResourceDriftIgnore>? ignores = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? readOnly = null)
    {
        if (string.IsNullOrWhiteSpace(planJson))
            return null;

        try
        {
            using var document = JsonDocument.Parse(planJson);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            List<DriftedResource> drifted = [];
            List<UnchangedResource> leftOutOnly = [];

            // A plan that found nothing carries no list at all, rather than an empty one.
            if (document.RootElement.TryGetProperty("resource_drift", out var listed))
            {
                foreach (var resource in listed.EnumerateArray())
                {
                    if (!resource.TryGetProperty("address", out var named) || named.GetString() is not { Length: > 0 } address
                        || !resource.TryGetProperty("change", out var change))
                    {
                        continue;
                    }

                    var type = resource.TryGetProperty("type", out var typed) ? typed.GetString() ?? string.Empty : string.Empty;
                    var covering = (ignores ?? []).Where(rule => rule.Covers(type, address)).ToList();
                    var setByProvider = readOnly?.GetValueOrDefault(type) ?? [];

                    switch (ResourceOf(address, $"every {type}", change, covering, setByProvider))
                    {
                        case ({ } found, _):
                            drifted.Add(found);
                            break;
                        case (_, { } same):
                            leftOutOnly.Add(same);
                            break;
                    }
                }
            }

            var read = drifted.Select(resource => resource.Address)
                .Concat(leftOutOnly.Select(resource => resource.Address))
                .ToHashSet(StringComparer.Ordinal);
            var unchanged = (document.RootElement.TryGetProperty("prior_state", out var refreshed)
                    ? TerraformStateReader.Managed(refreshed)
                    : [])
                .Where(resource => !read.Contains(resource.Address))
                .Select(resource => new UnchangedResource(resource.Address, resource.Values, resource.Sensitive));

            return DriftFindings.Bounded(drifted, [.. leftOutOnly, .. unchanged]);
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The resource as found. It is gone when its real object was deleted. It is changed when an attribute differs that
    /// no rule leaves out. It is unchanged when only what a rule leaves out differs. It is neither when nothing
    /// differs, such as for a read or a no-op.
    /// </summary>
    private static (DriftedResource? Drifted, UnchangedResource? Unchanged) ResourceOf(
        string address,
        string everyOfType,
        JsonElement change,
        IReadOnlyList<ResourceDriftIgnore> covering,
        IReadOnlyList<string> setByProvider)
    {
        var actions = change.TryGetProperty("actions", out var listed) && listed.ValueKind == JsonValueKind.Array
            ? listed.EnumerateArray().Select(action => action.GetString()).ToList()
            : [];

        var before = TerraformStateReader.Attributes(TerraformStateReader.Read(change, "before"));
        var after = TerraformStateReader.Attributes(TerraformStateReader.Read(change, "after"));
        var sensitive = TerraformStateReader.SensitiveIn(
            before.Keys.Union(after.Keys),
            TerraformStateReader.Read(change, "before_sensitive"), TerraformStateReader.Read(change, "after_sensitive"));

        if (actions.Contains("delete"))
        {
            // Everything it held is gone, as Terraform lists every attribute of a resource deleted outside it.
            var held = before.Where(attribute => attribute.Value.ValueKind != JsonValueKind.Null).Select(attribute => attribute.Key);
            return (new DriftedResource(
                address, DriftChange.Gone, [], TerraformStateReader.Side(before, held, sensitive), null,
                TerraformStateReader.Masked(held, sensitive)), null);
        }

        if (!actions.Contains("update"))
            return (null, null);

        // A rule's attributes first, so an attribute both a rule and the provider's schema leave out is named with the rule.
        var ruled = covering
            .SelectMany(rule => rule.Attributes.Select(path =>
                (Path: path, Rule: rule.Said, Steps: TerraformAttributePath.Steps(path), ReadOnly: false)))
            .Where(path => path.Steps.Count > 0)
            .ToList();
        var ignored = ruled
            .Concat(setByProvider
                .Where(name => !ruled.Any(path => path.Path == name))
                .Select(name => (Path: name, Rule: everyOfType, Steps: TerraformAttributePath.Steps(name), ReadOnly: true))
                .Where(path => path.Steps.Count > 0))
            .ToList();
        var (comparedBefore, comparedAfter) = (TerraformAttributePath.Without(before, ignored.Select(path => path.Steps)),
            TerraformAttributePath.Without(after, ignored.Select(path => path.Steps)));

        List<string> changed =
        [
            .. comparedBefore.Keys.Union(comparedAfter.Keys)
                .Where(name => !(comparedBefore.TryGetValue(name, out var left) && comparedAfter.TryGetValue(name, out var right)
                                 && JsonElement.DeepEquals(left, right)))
                .Order(StringComparer.Ordinal)
        ];
        List<LeftOutChange> leftOut =
        [
            .. ignored.Where(path => !TerraformAttributePath.SameAt(before, after, path.Steps))
                .Select(path => new LeftOutChange(path.Path, path.Rule, path.ReadOnly))
                .DistinctBy(path => path.Path)
                .OrderBy(path => path.Path, StringComparer.Ordinal)
        ];

        // The whole resource on each side, as Terraform's output shows it with what changed marked among the rest, so a
        // reader can see a change in its place; only what changed where the whole would be too long to keep.
        var shown = before.Keys.Union(after.Keys)
            .Where(name => changed.Contains(name) || IsSet(before, name) || IsSet(after, name))
            .Order(StringComparer.Ordinal)
            .ToList();
        var wholeBefore = TerraformStateReader.Side(before, shown, sensitive);
        var wholeAfter = TerraformStateReader.Side(after, shown, sensitive);

        if (changed.Count == 0 && leftOut.Count > 0)
        {
            return (null, new UnchangedResource(
                address, wholeAfter, TerraformStateReader.Masked(shown, sensitive), Before: wholeAfter is null ? null : wholeBefore,
                LeftOut: leftOut));
        }

        var kept = leftOut.Count == 0 ? null : leftOut;

        return (wholeBefore is not null && wholeAfter is not null
            ? new DriftedResource(
                address, DriftChange.Changed, changed, wholeBefore, wholeAfter, TerraformStateReader.Masked(shown, sensitive),
                LeftOut: kept)
            : new DriftedResource(
                address, DriftChange.Changed, changed, TerraformStateReader.Side(before, changed, sensitive),
                TerraformStateReader.Side(after, changed, sensitive), TerraformStateReader.Masked(changed, sensitive),
                LeftOut: kept), null);
    }

    /// <summary>
    /// Whether a side holds a value for the attribute. Terraform shows no attribute that is null on both sides.
    /// </summary>
    private static bool IsSet(Dictionary<string, JsonElement> side, string name) =>
        side.TryGetValue(name, out var value) && value.ValueKind != JsonValueKind.Null;
}
