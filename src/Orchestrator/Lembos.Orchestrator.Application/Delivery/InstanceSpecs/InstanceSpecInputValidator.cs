using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;
using EnvironmentFit = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.EnvironmentFit;
using IEnvironmentReader = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.IEnvironmentReader;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>
/// Checks a spec version's input values against the blueprint they are written for, the
/// entries they read from, and the graph they take part in.
/// </summary>
/// <remarks>
/// This lives in the application layer rather than the aggregate, because none of these questions can be answered
/// from inside an <c>InstanceSpec</c>. The inputs live on a <c>BlueprintVersion</c>, which the spec only refers to. A
/// dependency's outputs live on another entry's blueprint. A cycle is a property of every spec at once. An aggregate
/// that could answer these questions would already have given up its boundary.
/// </remarks>
public interface IInstanceSpecInputValidator
{
    /// <summary>
    /// Refuses values that are not valid. It is called only at the publish transition. A draft resolves nothing, and
    /// refusing to save a half-written draft would stop an author on the way to a shape that is fine.
    /// </summary>
    /// <remarks>
    /// Takes the values rather than the version they belong to, so a caller can check what it is
    /// about to write before it writes it. Publishing a fresh version would otherwise have to build
    /// one, check it, and build it again.
    /// </remarks>
    /// <param name="intent">
    /// The placement intent whose per-environment overrides are checked alongside the base values. An override fills
    /// the same blueprint property under the same rules. Leaving it unchecked would let through a value that the spec
    /// side may not supply, by writing it one environment at a time.
    /// </param>
    ValueTask EnsurePublishableAsync(
        InstanceSpec spec,
        string versionTag,
        EntityRef blueprintVersionRef,
        IReadOnlyList<InputValue> values,
        CancellationToken cancellationToken,
        PlacementIntent? intent = null,
        ReleaseGraph? graph = null,
        RetentionPolicy? retention = null);

    /// <summary>
    /// The same checks, with each problem under the section of the version it is about. A draft's readiness shows
    /// these problems, and publishing refuses because of them (ADR017).
    /// </summary>
    ValueTask<IReadOnlyList<ReadinessItem>> ProblemsAsync(
        InstanceSpec spec,
        EntityRef blueprintVersionRef,
        IReadOnlyList<InputValue> values,
        CancellationToken cancellationToken,
        PlacementIntent? intent = null,
        ReleaseGraph? graph = null,
        RetentionPolicy? retention = null);
}

internal sealed class InstanceSpecInputValidator(
    IComponentReader components,
    IResourceReader resources,
    ISoftwareSystemReader systems,
    IBlueprintReader blueprints,
    IInstanceSpecReader specs,
    IEnvironmentReader environments,
    IEnvironmentInstanceReader environmentInstances,
    IPlacementRuleReader rules) : IInstanceSpecInputValidator
{
    public async ValueTask EnsurePublishableAsync(
        InstanceSpec spec,
        string versionTag,
        EntityRef blueprintVersionRef,
        IReadOnlyList<InputValue> values,
        CancellationToken cancellationToken,
        PlacementIntent? intent = null,
        ReleaseGraph? graph = null,
        RetentionPolicy? retention = null)
    {
        var problems = await ProblemsAsync(spec, blueprintVersionRef, values, cancellationToken, intent, graph, retention);

        if (problems.Count == 0)
            return;

        throw new OrchestratorDomainException(
            $"Version '{versionTag}' cannot be published:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, problems.Select(problem => $"  • {problem.Note}")));
    }

    public async ValueTask<IReadOnlyList<ReadinessItem>> ProblemsAsync(
        InstanceSpec spec,
        EntityRef blueprintVersionRef,
        IReadOnlyList<InputValue> values,
        CancellationToken cancellationToken,
        PlacementIntent? intent = null,
        ReleaseGraph? graph = null,
        RetentionPolicy? retention = null)
    {
        var builtAgainst = new List<string>();
        var placement = new List<string>();
        var releasePath = new List<string>();
        var inputs = new List<string>();
        var kept = new List<string>();

        CheckGraphAgainstIntent(intent, graph, releasePath);
        await CheckProductionIsReachedFromBelowAsync(graph, releasePath, cancellationToken);

        var contract = await ContractAsync(spec, blueprintVersionRef, builtAgainst, cancellationToken);

        if (intent is not null)
            await CheckIntentAgainstEnvironmentsAsync(spec, intent, contract, placement, cancellationToken);

        if (contract is not null)
        {
            CheckAgainstBlueprint(contract, values, inputs);
            CheckRequiredAreAnswered(contract, values, intent, inputs);
            CheckRetentionAgainstBlueprint(contract, retention, kept);
        }

        await CheckDependencyTargetsAsync(values, inputs, cancellationToken);
        await CheckDependenciesAreDeclaredAsync(spec, values, inputs, cancellationToken);
        await CheckForCyclesAsync(spec, values, inputs, cancellationToken);

        // Each environment's overrides, and each slot's, separately, so a problem names the layer it came from — all of
        // them at once, since an author fixing three environments wants all three, not one per attempt.
        foreach (var entry in intent?.Entries ?? [])
        {
            // Each layer with what lies above it — Common for the environment's, the environment's over that for a
            // slot's — since a merge is checked against what it merges into.
            var environmentReads = InputLayering.Over(values, entry.InputOverrides, entry.EnvironmentRules);
            var layers = new List<(string Where, IReadOnlyList<InputValue> Values, IReadOnlyList<InputMergeRule> Rules, IReadOnlyList<InputValue> Above)>
            {
                (entry.EnvironmentRef.ToString(), entry.InputOverrides, entry.EnvironmentRules, values)
            };
            layers.AddRange(entry.SlotOverrides.Select(pair =>
                ($"{entry.EnvironmentRef}/{pair.Key}", pair.Value, entry.RulesFor(pair.Key), environmentReads)));

            foreach (var (where, layer, layerRules, above) in layers.Where(layer => layer.Values.Count > 0 || layer.Rules.Count > 0))
            {
                var layerProblems = new List<string>();

                if (contract is not null)
                {
                    CheckAgainstBlueprint(contract, layer, layerProblems);
                    CheckMergeRules(contract, layer, layerRules, above, layerProblems);
                }

                await CheckDependencyTargetsAsync(layer, layerProblems, cancellationToken);
                await CheckDependenciesAreDeclaredAsync(spec, layer, layerProblems, cancellationToken);
                await CheckForCyclesAsync(spec, layer, layerProblems, cancellationToken);

                inputs.AddRange(layerProblems.Select(problem => $"override for {where}: {problem}"));
            }
        }

        return
        [
            .. Blocked(InstanceSpecSections.BuiltAgainst, builtAgainst),
            .. Blocked(InstanceSpecSections.DestinationsAndReleasePath, [.. placement, .. releasePath]),
            .. Blocked(InstanceSpecSections.Inputs, inputs),
            .. Blocked(InstanceSpecSections.Retention, kept)
        ];
    }

    /// <summary>
    /// The blueprint takes the snapshot that a retention asks for before a destroy. A retention that asks for one is
    /// refused here when the blueprint version cannot take it, as a teardown refuses it, rather than published. A
    /// placement under such a retention could never be torn down, and a drain waiting on it would never end.
    /// </summary>
    private static void CheckRetentionAgainstBlueprint(Contract contract, RetentionPolicy? retention, List<string> problems)
    {
        if (retention is not { DeletionProtected: false, SnapshotBeforeDecommission: true } || contract.Version.ReadsSnapshotBeforeDestroy)
            return;

        problems.Add(
            $"It asks for a snapshot before a destroy, and version '{contract.Version.VersionTag}' of '{contract.BlueprintName}' "
            + $"cannot take one: no input reads {BlueprintVersion.SnapshotBeforeDestroy}. Choose a retention without a "
            + "snapshot, or a blueprint version that reads it.");
    }

    private static IEnumerable<ReadinessItem> Blocked(string section, IEnumerable<string> problems) =>
        problems.Select(problem => new ReadinessItem(section, ReadinessStatus.Blocked, problem));

    /// <summary>
    /// That every node of the release graph promotes into an environment that the intent names.
    /// </summary>
    /// <remarks>
    /// This invariant keeps the two halves of a version from contradicting each other, and it is the reason the graph
    /// lives on the version at all. A shared path could name <c>prod-eu-north</c> for a component that occupies only
    /// <c>prod/eu-west</c>, a place it will never be in. Nothing would notice until a promotion had nowhere to go.
    /// </remarks>
    private static void CheckGraphAgainstIntent(
        PlacementIntent? intent,
        ReleaseGraph? graph,
        List<string> problems)
    {
        if (graph is null)
            return;

        if (intent is null)
        {
            problems.Add(
                "this version carries a release graph and no placement intent, so every node names an "
                + "environment it never asked to run in. Declare where it runs, or drop the graph.");
            return;
        }

        foreach (var node in graph.Nodes)
        {
            if (intent.EntryFor(node.EnvironmentRef) is null)
            {
                problems.Add(
                    $"release node '{node.Key}' promotes into {node.EnvironmentRef}, which this version's "
                    + "placement intent does not name. A graph cannot promote somewhere the version never "
                    + "asked to run.");
            }
        }
    }

    /// <summary>
    /// That a path which deploys below production reaches production through that lower stage. A production node may
    /// not be an entry point when the path has a lower stage to go through first.
    /// </summary>
    /// <remarks>
    /// A release walks its path in order (ADR015). So when a path enters production only after a lower stage, a
    /// release reaches production only once something below has run it. This is asked once of the path, instead of
    /// by a gate on every promotion. A path that names only production has nothing below to go through, and is not
    /// refused.
    /// </remarks>
    private async ValueTask CheckProductionIsReachedFromBelowAsync(
        ReleaseGraph? graph,
        List<string> problems,
        CancellationToken ct)
    {
        if (graph is null)
            return;

        var production = new HashSet<string>(StringComparer.Ordinal);
        var below = false;

        foreach (var node in graph.Nodes)
        {
            if ((await environments.GetAsync(node.EnvironmentRef.Id, ct))?.Stage.IsProduction == true)
                production.Add(node.Key);
            else
                below = true;
        }

        if (!below)
            return;

        foreach (var entry in graph.EntryNodes.Where(node => production.Contains(node.Key)))
        {
            problems.Add(
                $"release node '{entry.Key}' enters production straight after release, though the path deploys below "
                + "production too. Lead into it from a lower stage, so a release reaches production only once "
                + "something below has run it.");
        }
    }

    /// <summary>
    /// That every slot the intent names exists, and that the rule governing each environment allows it.
    /// </summary>
    /// <remarks>
    /// Both refusals happen here, at publish, because an author can still act on them: rename a slot they mistyped,
    /// or choose among the slots a rule allows. They are checked against what is true now: the environment's
    /// effective version and the rules in force. Either may change after publish. The resolver then reports the slot
    /// as undeclared or clamped, rather than asking a published version to choose again.
    /// <para>
    /// A rule that <i>refuses</i> the environment is not a publish error. Wanting an environment and
    /// being told no by a rule with a name is a legitimate outcome the plan reports, not a mistake in
    /// the declaration.
    /// </para>
    /// <para>
    /// <b>An environment the blueprint version was not designed for is a publish error</b> (ADR014). When the
    /// blueprint version names the environment blueprints it runs on, each environment must be built from one of them.
    /// Each environment must also answer every <c>environment.outputs.*</c> name that the version reads. The version
    /// is refused here with the missing names, rather than a deploy finding them.
    /// </para>
    /// </remarks>
    private async ValueTask CheckIntentAgainstEnvironmentsAsync(
        InstanceSpec spec,
        PlacementIntent intent,
        Contract? contract,
        List<string> problems,
        CancellationToken ct)
    {
        var workload = await PlacementContexts.BuildWorkloadAsync(
            spec.SubjectRef.Type, spec.SubjectRef.Id, components, resources, systems, blueprints, ct);

        var activeRules = await rules.GetActiveAsync(ct);

        foreach (var entry in intent.Entries)
        {
            var environment = await environments.GetAsync(entry.EnvironmentRef.Id, ct);

            if (environment is null)
            {
                problems.Add($"the placement intent names {entry.EnvironmentRef}, which does not exist.");
                continue;
            }

            if (environment.EffectiveVersion is not { } version)
            {
                problems.Add(
                    $"the placement intent names '{environment.Name}', which has no published version and "
                    + "so declares no slots yet.");
                continue;
            }

            var declared = entry.SlotNames.Where(slotName => version.FindSlot(slotName) is not null).ToList();

            foreach (var slotName in entry.SlotNames.Except(declared, StringComparer.Ordinal))
            {
                problems.Add(
                    $"the placement intent names slot '{slotName}' of '{environment.Name}', which its "
                    + $"effective version does not declare. It declares: "
                    + $"{string.Join(", ", version.Slots.Select(slot => slot.Name))}.");
            }

            // A draining slot is one its occupants have to leave, and a release of a version naming it is refused
            // (ReleaseVersionCheck). Said on the draft, so the author learns it before publishing rather than at the
            // release, in the words the refusal would use.
            var realisations = await environmentInstances.GetForEnvironmentAsync(environment.Id, ct);

            foreach (var slot in realisations.Where(slot => declared.Contains(slot.SlotName) && slot.State == SlotStatus.Draining))
            {
                problems.Add(
                    $"slot '{slot.SlotName}' of '{environment.Name}' is draining"
                    + $"{(slot.DrainingUntil is { } until ? $" until {until:yyyy-MM-dd}" : "")}: nothing new is released "
                    + "there. Remove it from this version, then tear down what stands there — the slot's drain plan "
                    + "lists it.");
            }

            if (contract is not null)
            {
                problems.AddRange(EnvironmentFit.Problems(new EnvironmentFit.Placement(
                    $"'{contract.BlueprintName}@{contract.Version.VersionTag}'",
                    contract.Version,
                    environment.Name.ToString(),
                    version,
                    await EnvironmentHandlers.BlueprintVersionAsync(version, blueprints, ct),
                    [.. version.Slots.Where(slot => entry.Occupies(slot.Name)).Select(slot => slot.Name)])));
            }

            var candidate = new EnvironmentCandidate(
                entry.EnvironmentRef,
                environment.Type,
                environment.Stage,
                version.Slots,
                version.Slots.Select(slot => slot.Name).ToHashSet(StringComparer.Ordinal),
                DrainingSlots.Of(realisations).In(environment.Id));

            if (PlacementResolver.RulesFor(workload, candidate, activeRules).FirstOrDefault() is not
                { Admits: true, RestrictsSlots: true } governing)
            {
                continue;
            }

            var permitted = governing
                .PermittedOf(entry.EnvironmentRef, [.. version.Slots.Where(slot => entry.Occupies(slot.Name))])
                .Select(slot => slot.Name)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var slotName in declared.Where(slotName => !permitted.Contains(slotName)))
            {
                problems.Add(
                    $"placement rule '{governing.Name}' does not allow slot '{slotName}' of "
                    + $"'{environment.Name}'. It allows: "
                    + $"{string.Join(", ", governing.AllowedSlots.Where(slot => slot.EnvironmentRef == entry.EnvironmentRef).Select(slot => slot.SlotName))}.");
            }
        }
    }

    // ── The provider split ──

    /// <summary>The blueprint version a spec version is written against, and the names to show it with.</summary>
    private sealed record Contract(string BlueprintName, WorkloadBlueprintVersion Version);

    /// <summary>
    /// The version the author chose, once it is known to be a version of the subject's blueprint and in service.
    /// </summary>
    /// <remarks>
    /// Values are checked against the version the author chose, not against whatever is newest. That is the whole
    /// reason a spec version records one. The blueprint's latest runnable version is not always the one anything
    /// pins. So a value that is valid under the newest inputs could be invalid under the pinned ones, and nothing
    /// would notice until a deployment.
    /// <para>
    /// A wrong version is refused whatever the values say, because it is a statement about the spec rather than about
    /// any one value. A version written against a blueprint that its subject is not built from was checked against
    /// the wrong contract.
    /// </para>
    /// </remarks>
    private async ValueTask<Contract?> ContractAsync(
        InstanceSpec spec,
        EntityRef blueprintVersionRef,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        var subject = spec.SubjectRef.Type switch
        {
            CatalogEntityTypes.Component when await components.GetAsync(spec.SubjectRef.Id, cancellationToken) is { } component =>
                (Type: "component", Name: component.Name.ToString(), component.BlueprintId),
            CatalogEntityTypes.Resource when await resources.GetAsync(spec.SubjectRef.Id, cancellationToken) is { } resource =>
                (Type: "resource", Name: resource.Name.ToString(), resource.BlueprintId),
            _ => ((string Type, string Name, Guid BlueprintId)?)null
        };

        if (subject is not { } named
            || await blueprints.GetAsync(named.BlueprintId, cancellationToken) is not { } blueprint)
        {
            return null;
        }

        if (blueprint.FindVersion(blueprintVersionRef.Id) is not WorkloadBlueprintVersion blueprintVersion)
        {
            problems.Add(
                $"This version is written against {blueprintVersionRef}, which is not a version of " +
                $"'{blueprint.Name}' — the blueprint {named.Type} '{named.Name}' is built from.");
            return null;
        }

        if (!blueprintVersion.IsResolvable)
        {
            problems.Add(
                $"Version '{blueprintVersion.VersionTag}' of '{blueprint.Name}' is " +
                $"{blueprintVersion.Status.ToString().ToLowerInvariant()}, so nothing may be written " +
                "against it. A draft's content can still move, and a withdrawn version is out of service.");
            return null;
        }

        return new Contract(blueprint.Name.ToString(), blueprintVersion);
    }

    /// <summary>
    /// That every value fills an input the spec side is actually allowed to fill, and that a literal could be
    /// that input's value.
    /// </summary>
    private static void CheckAgainstBlueprint(Contract contract, IReadOnlyList<InputValue> values, List<string> problems)
    {
        foreach (var value in values)
        {
            var input = contract.Version.FindInput(value.Name);

            if (input is null)
            {
                problems.Add(
                    $"'{value.Name}' is not an input of blueprint '{contract.BlueprintName}' " +
                    $"{contract.Version.VersionTag}.");
                continue;
            }

            // Three reasons a value has no business being here, and they are different mistakes. A closed path is
            // nobody's; one opened to another side is that side's; an unbound one is the module's default. What
            // survives them is then checked for whether it could actually be the input's value.
            var verdict = input.SupplyAt(
                InputProvider.Spec, ValuePath.MemberPath(value.Name), (value.Expression as LiteralExpression)?.Json);

            if (verdict is { Refusal: SupplyRefusal.Closed, Binding: { } closed })
            {
                problems.Add(
                    $"'{value.Name}' is supplied by the blueprint and not open to override. " +
                    $"It resolves to {closed.Expression}.");
                continue;
            }

            if (verdict is { Refusal: SupplyRefusal.OtherSide, Binding.Provider: { } other })
            {
                problems.Add($"'{value.Name}' is not open to the spec side; the blueprint leaves it to {other}.");
                continue;
            }

            if (verdict.Refusal == SupplyRefusal.Nobody)
            {
                problems.Add($"'{value.Name}' is open to no side; the module's own default answers it.");
                continue;
            }

            if (value.Expression is SecretExpression && !input.TakesObjectAt(value.Name))
            {
                problems.Add($"'{value.Name}' cannot take a secret: a secret is a reference the module mounts, an object, and its type takes none.");
                continue;
            }

            if (value.Expression is not LiteralExpression { Json: var literal })
                continue;

            // Parts answered on their own — a list item's name from a template — are part of this value's shape, so the
            // check reads the literal with each such part present.
            literal = InputTypeCheck.WithParts(input, value, values) ?? literal;

            if (InputTypeCheck.Explain(input, value.Name, literal) is { } mismatch)
            {
                problems.Add($"'{value.Name}': {mismatch}.");
                continue;
            }

            CheckLiteralIsEnvironmentAgnostic(value.Name, literal, input, problems);
        }
    }

    /// <summary>
    /// That each rule a layer applies can be applied. The rule must be for an input the blueprint has. It must match
    /// list items on a member that the items declare. It must merge into a list that the layers above write as a value.
    /// </summary>
    /// <remarks>
    /// A merge is worked out on the values as written (<see cref="InputLayering"/>), so a list that it merges into must
    /// be written above. An item is matched on its key as written. A key read from a dependency is only known where it
    /// runs, so an item with such a key cannot be matched, and is appended beside the item it was meant to change.
    /// </remarks>
    private static void CheckMergeRules(
        Contract contract,
        IReadOnlyList<InputValue> layer,
        IReadOnlyList<InputMergeRule> rules,
        IReadOnlyList<InputValue> above,
        List<string> problems)
    {
        foreach (var rule in rules)
        {
            if (contract.Version.FindInput(rule.InputName) is not { } input)
            {
                problems.Add($"'{rule.InputName}' has a merge rule but is not an input of blueprint '{contract.BlueprintName}' {contract.Version.VersionTag}.");
                continue;
            }

            if (rule.Mode != InputMergeMode.Merge)
                continue;

            // The type the rule is for: the input's, or — for a property's own rule — that property's within it.
            var type = ParseNode(input.TypeSchema) as System.Text.Json.Nodes.JsonObject;

            foreach (var segment in ValuePath.Parse(ValuePath.MemberPath(rule.InputName)).Where(segment => !segment.IsIndex))
                type = type?["properties"]?[segment.Member!] as System.Text.Json.Nodes.JsonObject;

            if (type is null && rule.InputName != input.Name)
            {
                problems.Add($"'{rule.InputName}' has a merge rule but its input declares no such property.");
                continue;
            }

            var isList = type?["type"]?.ToString() == "array";

            if (rule.Key is { } key && (!isList || type?["items"]?["properties"]?[key] is null))
            {
                problems.Add($"'{rule.InputName}' is merged on '{key}', which {(isList ? "its items do not declare" : "only a list of objects has")}.");
                continue;
            }

            if (!isList || layer.All(value => value.Name != rule.InputName))
                continue;

            if (InputLayering.WrittenAt(above, rule.InputName) is not System.Text.Json.Nodes.JsonArray aboveItems)
            {
                problems.Add($"'{rule.InputName}' merges into a list nothing above writes as a value — write it on Common, or override it here.");
                continue;
            }

            // An item is matched on its key as written; one whose key is answered another way — a template, a
            // dependency — matches nothing and is appended, which is what writing a new item that way means.
        }
    }

    private static System.Text.Json.Nodes.JsonNode? ParseNode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// That every required input that the blueprint leaves to the spec, with no default of its own, is answered. The
    /// version's values may answer it. Otherwise, in every slot the version runs in, the slot's environment or the
    /// slot itself must answer it.
    /// </summary>
    /// <remarks>
    /// A spec version is the only place where its blueprint's spec inputs are answered. So a gap here is a plan that
    /// fails for whoever deploys next, rather than for the author who could fix it. A value for one member
    /// (<c>ingress.host</c>) counts as answering the input. Whether the module needs the rest is a question for its
    /// type, which the literal check already asked.
    /// <para>
    /// A slot dimension of the same name is not counted, although the resolver passes one through. A spec is
    /// environment-agnostic and cannot know every slot it will land in. A blueprint that relies on a dimension binds
    /// the input to <c>environment.slot.dimensions.*</c>, which gives the input an answer of its own.
    /// </para>
    /// </remarks>
    private static void CheckRequiredAreAnswered(
        Contract contract,
        IReadOnlyList<InputValue> values,
        PlacementIntent? intent,
        List<string> problems)
    {
        static bool Answers(IEnumerable<InputValue> supplied, string name) =>
            supplied.Any(value => ValuePath.Root(value.Name) == name);

        var unanswered = contract.Version.InputsAt(level: null)
            .Where(input => input is { Required: true, Value: null } && input.MaySupply(InputProvider.Spec))
            .Where(input => !Answers(values, input.Name))
            .Where(input => intent is not { Entries.Count: > 0 } named
                            || !named.Entries.All(entry => Answers(entry.InputOverrides, input.Name)
                                                           || entry.SlotNames.All(slot => Answers(entry.OverridesFor(slot), input.Name))))
            .Select(input => $"'{input.Name}'")
            .ToList();

        if (unanswered.Count > 0)
        {
            problems.Add(
                $"{string.Join(", ", unanswered)} {(unanswered.Count == 1 ? "is" : "are")} required by blueprint "
                + $"'{contract.BlueprintName}' {contract.Version.VersionTag}, which leaves "
                + $"{(unanswered.Count == 1 ? "it" : "them")} to the spec with no default.");
        }
    }

    /// <summary>
    /// That a literal written over a default which reads the environment could hold in every
    /// environment.
    /// </summary>
    /// <remarks>
    /// The rule itself lives with the input, in the domain, because the editor has to apply the same rule. A field
    /// that an author can fill and that this check will always refuse is worse than no field at all. This method
    /// decides only what to say about it.
    /// <para>
    /// It is checked against the paths the literal actually fills. <c>ingress</c> reads the environment at
    /// <c>className</c> and <c>host</c> and not at <c>enabled</c>, so a literal supplying only <c>enabled</c> is not
    /// refused because of the other members of <c>ingress</c>.
    /// </para>
    /// </remarks>
    private static void CheckLiteralIsEnvironmentAgnostic(
        string valueName,
        string literalJson,
        InputDefinition input,
        List<string> problems)
    {
        // The value may address a member below the input, so the paths the rule yields have to be
        // read relative to the same point.
        var below = RelativePath(valueName, input.Name);

        foreach (var bound in input.EnvironmentBoundPaths())
        {
            // Only what sits at or under what this value names. A value written for
            // `ingress.enabled` has nothing to do with the rule that binds `ingress.host`.
            if (!IsAtOrUnder(bound.Path, below, out var withinLiteral))
                continue;

            // Nothing was written there, so nothing replaced the default. A literal object filling
            // `enabled` leaves `host` to the blueprint.
            if (!InputTypeCheck.Fills(literalJson, withinLiteral))
                continue;

            var fullPath = bound.Path.Length == 0 ? input.Name : $"{input.Name}.{bound.Path}";

            problems.Add(
                $"'{fullPath}' takes its value from {bound.Reference}, which differs per " +
                "environment, and its type does not close the values it may take — so a literal " +
                "here would pin one environment's answer into a declaration meant to hold for all " +
                "of them. Supply a reference or a template over the same names instead, or have " +
                "the blueprint close the set with an 'enum'.");
        }
    }

    /// <summary>
    /// Whether <paramref name="boundPath"/> lies at or below <paramref name="valuePath"/>, and if
    /// so where inside the value that was written the bound member sits.
    /// </summary>
    private static bool IsAtOrUnder(string boundPath, string valuePath, out string within)
    {
        within = string.Empty;

        if (valuePath.Length == 0)
        {
            within = boundPath;
            return true;
        }

        if (boundPath == valuePath)
            return true;

        if (boundPath.StartsWith(valuePath + ".", StringComparison.Ordinal))
        {
            within = boundPath[(valuePath.Length + 1)..];
            return true;
        }

        return false;
    }

    /// <summary>
    /// The part of a value's name that addresses a member below the property — <c>host</c> for
    /// <c>ingress.host</c> named against <c>ingress</c>, and empty for the property itself.
    /// </summary>
    private static string RelativePath(string valueName, string propertyName) =>
        valueName.Length > propertyName.Length
        && valueName.StartsWith(propertyName, StringComparison.Ordinal)
        && valueName[propertyName.Length] == '.'
            ? valueName[(propertyName.Length + 1)..]
            : string.Empty;

    // ── Dependencies ──

    /// <summary>
    /// That every dependency names an entry that exists and reads an output that entry's blueprint
    /// declares.
    /// </summary>
    /// <remarks>
    /// A declared output is a promise, and only a deploy makes it a fact. So this check cannot prove that the output
    /// will be there. What it does remove is misspellings, as a whole class of failure. That is the strongest check
    /// available before an environment exists.
    /// </remarks>
    private async ValueTask CheckDependencyTargetsAsync(
        IReadOnlyList<InputValue> values,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        foreach (var value in values)
        {
            foreach (var reference in value.Expression.Reads.OfType<DependencyReference>())
            {
                var target = reference.Entry;
                var outputs = await OutputsForAsync(target, cancellationToken);

                if (outputs is null)
                {
                    problems.Add(
                        $"'{value.Name}' reads from {target}, which is not an entry this platform " +
                        "knows, or whose blueprint has no runnable version.");
                    continue;
                }

                if (!DeclaresOutput(outputs, reference.Output))
                {
                    problems.Add(
                        $"'{value.Name}' reads '{reference.Output}' from {target}, which its blueprint " +
                        "never publishes.");
                }
            }
        }
    }

    /// <summary>
    /// That every entry a value reads from is one that the subject already declares a dependency on.
    /// </summary>
    /// <remarks>
    /// The catalogue and the delivery model write the same edge from two directions. Without this check, a spec could
    /// read a resource that the catalogue has no dependency for. The relations map, which is what people actually look
    /// at to answer "what does this talk to", would then not draw it.
    /// <para>
    /// <b>Refused rather than created silently.</b> Declaring the dependency is a catalogue action with its own
    /// permission and its own audit entry. A spec publish that quietly added an edge to somebody else's picture of the
    /// catalogue would be a side effect that nobody asked for. The intended direction is the opposite one: the editor
    /// fills in a spec version's needs <i>from</i> the declared dependencies, for the author to confirm. That is editor
    /// work, not a publish rule.
    /// </para>
    /// <para>
    /// A subject the platform cannot load is not reported. It is either gone or unreadable, and
    /// both were already said by the check above.
    /// </para>
    /// </remarks>
    private async ValueTask CheckDependenciesAreDeclaredAsync(
        InstanceSpec spec,
        IReadOnlyList<InputValue> values,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        var targets = values
            .SelectMany(value => value.Expression.Reads.OfType<DependencyReference>().Select(reference => (value.Name, reference)))
            .ToList();

        if (targets.Count == 0)
            return;

        var subject = spec.SubjectRef.Type switch
        {
            CatalogEntityTypes.Component when await components.GetAsync(spec.SubjectRef.Id, cancellationToken) is { } component =>
                (Type: "component", Name: component.Name.ToString(), Declared: component.DependsOn.Select(dependency => dependency.Target)),
            CatalogEntityTypes.Resource when await resources.GetAsync(spec.SubjectRef.Id, cancellationToken) is { } resource =>
                (Type: "resource", Name: resource.Name.ToString(), Declared: resource.Dependencies.Select(dependency => dependency.Target)),
            _ => ((string Type, string Name, IEnumerable<EntityRef> Declared)?)null
        };

        if (subject is not { } named)
            return;

        var declared = named.Declared.ToHashSet();

        foreach (var (valueName, reference) in targets)
        {
            if (declared.Contains(reference.Entry))
                continue;

            problems.Add(
                $"'{valueName}' reads from {reference.Entry}, which '{named.Name}' does not " +
                $"declare a dependency on. Add it on the {named.Type}'s Dependencies tab first — a spec " +
                "reading something the catalogue has never heard of is an edge the relations map " +
                "cannot draw.");
        }
    }

    /// <summary>
    /// The outputs a catalogue entry's blueprint declares. Null where the entry, its blueprint, or
    /// a runnable version of that blueprint is missing — three different absences that all mean
    /// the same thing to the caller: there is nothing here to check against.
    /// </summary>
    private async ValueTask<IReadOnlyList<string>?> OutputsForAsync(EntityRef target, CancellationToken cancellationToken)
    {
        var blueprintId = target.Type switch
        {
            CatalogEntityTypes.Component =>
                (await components.GetAsync(target.Id, cancellationToken))?.BlueprintId,
            CatalogEntityTypes.Resource =>
                (await resources.GetAsync(target.Id, cancellationToken))?.BlueprintId,
            _ => null
        };

        if (blueprintId is null)
            return null;

        var blueprint = await blueprints.GetAsync(blueprintId.Value, cancellationToken);

        return blueprint?.LatestRunnable is { } version
            ? [.. version.EveryOutput.Select(at => at.Output.Name)]
            : null;
    }

    /// <summary>
    /// Whether the blueprint publishes the output. One that declares no outputs promises nothing in particular,
    /// so it cannot contradict a reference either.
    /// </summary>
    private static bool DeclaresOutput(IReadOnlyList<string> outputs, string outputKey) =>
        outputs.Count == 0 || outputs.Contains(outputKey, StringComparer.Ordinal);

    // ── Cycles ──

    /// <summary>
    /// That publishing this version does not close a loop of components, or of resources, reading each other's
    /// outputs.
    /// </summary>
    /// <remarks>
    /// Stated over <b>spec versions</b>, not subjects: two subjects may legitimately reference
    /// each other's outputs across different versions, and a rule stated over subjects would
    /// refuse a graph that is actually acyclic. The graph is built from each subject's effective
    /// version plus the version being published, which is exactly the graph that would be live if
    /// this publish succeeded.
    /// <para>
    /// A release waits for what it reads to be built (ADR015), so a loop would leave each release waiting for the
    /// other.
    /// </para>
    /// <para>
    /// The path is named, because "there is a cycle" without it is a puzzle rather than a message.
    /// </para>
    /// </remarks>
    private async ValueTask CheckForCyclesAsync(
        InstanceSpec spec,
        IReadOnlyList<InputValue> values,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        var origin = spec.SubjectRef.Id;
        if (DependencyTargets(values).Count == 0)
            return;

        // Depth-first from the subject being published, following the effective version of every
        // subject reached. `path` is the trail, so the message can show the loop rather than
        // assert one.
        var visited = new HashSet<Guid> { origin };
        var path = new List<Guid> { origin };

        if (await FindCycleAsync(origin, values, visited, path, cancellationToken))
        {
            var names = new List<string>();
            foreach (var id in path)
            {
                names.Add((await components.GetAsync(id, cancellationToken))?.Name.ToString()
                          ?? (await resources.GetAsync(id, cancellationToken))?.Name.ToString()
                          ?? id.ToString());
            }

            problems.Add($"Publishing this closes a dependency cycle: {string.Join(" → ", names)}.");
        }
    }

    private async ValueTask<bool> FindCycleAsync(
        Guid origin,
        IReadOnlyList<InputValue> values,
        HashSet<Guid> visited,
        List<Guid> path,
        CancellationToken cancellationToken)
    {
        foreach (var next in DependencyTargets(values))
        {
            if (next == origin)
            {
                path.Add(next);
                return true;
            }

            if (!visited.Add(next))
                continue;

            var effective = (await specs.GetBySubjectIdAsync(next, cancellationToken))?.EffectiveVersion;
            if (effective is null)
                continue;

            path.Add(next);
            if (await FindCycleAsync(origin, effective.InputValues, visited, path, cancellationToken))
                return true;

            path.RemoveAt(path.Count - 1);
        }

        return false;
    }

    /// <summary>The components and resources whose outputs <paramref name="values"/> read.</summary>
    private static List<Guid> DependencyTargets(IReadOnlyList<InputValue> values) =>
        [.. values
            .SelectMany(value => value.Expression.Reads)
            .OfType<DependencyReference>()
            .Where(reference => reference.Entry.Type is CatalogEntityTypes.Component or CatalogEntityTypes.Resource)
            .Select(reference => reference.Entry.Id)
            .Distinct()];
}
