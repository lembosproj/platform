using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// Each resource type's read-only attributes, from its provider's schema: computed, and neither optional nor required.
/// The provider sets them and no configuration can, so a drift check shows a change to one and does not count it.
/// </summary>
/// <remarks>
/// <b>From the schema, not from a list.</b> <c>latest_restorable_time</c> on <c>aws_db_instance</c> moves on its own
/// every few minutes, and a refresh-only plan lists it as changed outside Terraform. No apply changes it back, so it is
/// not drift. The schema says which attributes are like it in every provider and version, so no blueprint author has to.
/// <para>
/// <b>Top-level attributes only.</b> A nested block's attribute is addressed through the block's index, which a type
/// does not know. <c>id</c> is left counted: a different id is a different object.
/// </para>
/// <para>
/// <b>Read once per set of providers.</b> The AWS provider's schema runs to tens of megabytes. What is kept is the names
/// alone, by the workspace's lock file, which says which providers at which versions answer.
/// </para>
/// </remarks>
internal static class TerraformReadOnlyAttributes
{
    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> Known = new();

    /// <summary>
    /// The read-only attributes for the workspace's providers, read from its schema the first time those providers are
    /// seen. Null where the schema cannot be read: the check then counts every change, as it did before.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>?> ForAsync(
        string workspace, Func<Task<string?>> readSchema)
    {
        var lockFile = Path.Combine(workspace, ".terraform.lock.hcl");
        var key = File.Exists(lockFile)
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(await File.ReadAllTextAsync(lockFile))))
            : null;

        if (key is not null && Known.TryGetValue(key, out var known))
            return known;

        var read = Of(await readSchema());

        if (key is not null && read is not null)
            Known[key] = read;

        return read;
    }

    /// <summary>The read-only attributes by resource type; null for a document this cannot read.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>>? Of(string? schemaJson)
    {
        if (string.IsNullOrWhiteSpace(schemaJson))
            return null;

        try
        {
            using var document = JsonDocument.Parse(schemaJson);

            if (!document.RootElement.TryGetProperty("provider_schemas", out var providers)
                || providers.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            Dictionary<string, IReadOnlyList<string>> byType = new(StringComparer.Ordinal);

            foreach (var provider in providers.EnumerateObject())
            {
                if (!provider.Value.TryGetProperty("resource_schemas", out var resources)
                    || resources.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (var resource in resources.EnumerateObject())
                {
                    if (!resource.Value.TryGetProperty("block", out var block)
                        || !block.TryGetProperty("attributes", out var attributes)
                        || attributes.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    List<string> readOnly =
                    [
                        .. attributes.EnumerateObject()
                            .Where(attribute => attribute.Name != "id" && IsTrue(attribute.Value, "computed")
                                                && !IsTrue(attribute.Value, "optional") && !IsTrue(attribute.Value, "required"))
                            .Select(attribute => attribute.Name)
                            .Order(StringComparer.Ordinal)
                    ];

                    if (readOnly.Count > 0)
                        byType[resource.Name] = readOnly;
                }
            }

            return byType;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsTrue(JsonElement attribute, string flag) =>
        attribute.TryGetProperty(flag, out var value) && value.ValueKind == JsonValueKind.True;
}
