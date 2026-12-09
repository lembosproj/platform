using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>
/// Checks what an environment version supplies against the inputs of the blueprint version it is built from:
/// the version's own values against the foundation, each slot's against the slot level.
/// </summary>
/// <remarks>
/// It is in the application layer for the same reason as <see cref="IInstanceSpecInputValidator"/>. The inputs live
/// on another aggregate, and a literal is checked by a JSON Schema validator that the domain does not have.
/// <para>
/// <b>A required input that nothing answers is refused</b>, as on the spec side. An environment version is the only
/// place where its blueprint's environment inputs are answered, so a gap here becomes a plan that fails for whoever
/// deploys next.
/// </para>
/// <para>
/// <b>A missing declared output or slot dimension is refused too.</b> This covers every output that the blueprint
/// leaves the version to declare (<c>DeclaredOutput</c>), and every dimension that it requires of a slot. The blueprint
/// promises the name to everything designed against it, and this version is where the promise is kept (ADR014).
/// </para>
/// <para>
/// Unlike a spec, an environment version has no environment-agnostic rule. It is the answer for one environment, so a
/// literal where the blueprint reads the environment is exactly what it is for.
/// </para>
/// </remarks>
internal static class EnvironmentVersionInputs
{
    /// <summary>
    /// Every value that is not valid, every required input left unanswered, every output left to declare that is not
    /// declared, and every required dimension that a slot does not carry. Each problem names where it is, and is listed
    /// under the section of the version it is about.
    /// </summary>
    internal static IReadOnlyList<ReadinessItem> Problems(EnvironmentVersion version, EnvironmentBlueprintVersion blueprintVersion)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(blueprintVersion);

        var own = new List<string>();

        // The foundation is built once and shared by every slot (ADR005), so no slot's dimension answers it.
        Check(version.InputValues, EnvironmentLevel.Foundation, blueprintVersion, own, where: null);
        CheckAnswered(version.InputValues, new HashSet<string>(StringComparer.Ordinal), EnvironmentLevel.Foundation, blueprintVersion, own, where: null);

        var slots = new List<string>();

        // A slot level that does not exist is refused on its own, with a message about the slot rather than
        // one per value.
        if (blueprintVersion.HasSlotLevel)
        {
            foreach (var slot in version.Slots)
            {
                var where = $"slot '{slot.Name}'";
                var dimensions = slot.Dimensions.Select(dimension => dimension.Key).ToHashSet(StringComparer.Ordinal);

                Check(slot.InputValues, EnvironmentLevel.Slot, blueprintVersion, slots, where);
                CheckAnswered(slot.InputValues, dimensions, EnvironmentLevel.Slot, blueprintVersion, slots, where);
            }
        }

        var outputs = new List<string>();
        CheckDeclaredOutputs(version, blueprintVersion, outputs);

        var carried = new List<string>();
        CheckDimensions(version, blueprintVersion, carried);

        return
        [
            .. Blocked(EnvironmentSections.Inputs, own),
            .. Blocked(EnvironmentSections.SlotInputs, slots),
            .. Blocked(EnvironmentSections.DeclaredOutputs, outputs),
            .. Blocked(EnvironmentSections.Slots, carried)
        ];
    }

    private static IEnumerable<ReadinessItem> Blocked(string section, IEnumerable<string> problems) =>
        problems.Select(problem => new ReadinessItem(section, ReadinessStatus.Blocked, problem));

    private static void CheckDimensions(
        EnvironmentVersion version,
        EnvironmentBlueprintVersion blueprintVersion,
        List<string> problems)
    {
        foreach (var slot in version.Slots)
        {
            var missing = blueprintVersion.Dimensions
                .Where(dimension => !slot.Dimensions.Any(carried => string.Equals(carried.Key, dimension.Name, StringComparison.Ordinal)))
                .Select(dimension => $"'{dimension.Name}'")
                .ToList();

            if (missing.Count > 0)
            {
                problems.Add(
                    $"Slot '{slot.Name}' carries no {string.Join(", ", missing)} dimension, which "
                    + $"'{blueprintVersion.VersionTag}' requires of every slot: what runs here reads "
                    + $"{(missing.Count == 1 ? "it" : "them")}.");
            }
        }
    }

    /// <summary>
    /// Checks that every output the blueprint leaves to the environment is declared, and that nothing is declared over
    /// an output that the blueprint's own provision publishes. The foundation's outputs are declared once on the
    /// version. The slot level's outputs are declared for every slot, by the slot or by the version for all slots.
    /// </summary>
    /// <remarks>
    /// A provision's value wins over a declared one (ResolutionContexts). So a declaration under a name that the
    /// provision publishes answers only until the first provision. After that it is never read, and nothing says so. A
    /// name that the blueprint does not publish at all can still be declared. That is how an environment offers a fact
    /// that some other blueprint reads.
    /// </remarks>
    private static void CheckDeclaredOutputs(
        EnvironmentVersion version,
        EnvironmentBlueprintVersion blueprintVersion,
        List<string> problems)
    {
        var builtPublished = blueprintVersion.EveryOutput.Where(at => at.Output.Source is not DeclaredOutput)
            .Select(at => at.Output.Name).ToHashSet(StringComparer.Ordinal);

        Shadowing(version.DeclaredOutputs, "this version declares", problems);

        foreach (var slot in version.Slots)
            Shadowing(slot.OutputOverrides, $"slot '{slot.Name}' overrides", problems);

        void Shadowing(IEnumerable<EnvironmentOutput> declared, string who, List<string> into)
        {
            var shadowed = declared.Where(output => builtPublished.Contains(output.Name))
                .Select(output => $"'{output.Name}'").ToList();

            if (shadowed.Count > 0)
            {
                into.Add(
                    $"{who} {string.Join(", ", shadowed)}, which the blueprint publishes itself when it is built. The "
                    + "built value wins, so the declared one would stop being read after the first provision.");
            }
        }

        var own = blueprintVersion.OutputsAt(EnvironmentLevel.Foundation)
            .Where(output => output.Source is DeclaredOutput && version.FindOutput(output.Name) is null)
            .Select(output => $"'{output.Name}'")
            .ToList();

        if (own.Count > 0)
        {
            problems.Add(
                $"{string.Join(", ", own)} {(own.Count == 1 ? "is an output" : "are outputs")} the blueprint leaves "
                + "every environment to declare, and this version does not.");
        }

        foreach (var slot in version.Slots)
        {
            var missing = blueprintVersion.OutputsAt(EnvironmentLevel.Slot)
                .Where(output => output.Source is DeclaredOutput && version.FindOutput(output.Name, slot.Name) is null)
                .Select(output => $"'{output.Name}'")
                .ToList();

            if (missing.Count > 0)
            {
                problems.Add(
                    $"slot '{slot.Name}': {string.Join(", ", missing)} {(missing.Count == 1 ? "is" : "are")} left to "
                    + "each slot to declare, and neither the slot nor the version does.");
            }
        }
    }

    private static void Check(
        IReadOnlyList<InputValue> values,
        EnvironmentLevel level,
        EnvironmentBlueprintVersion blueprintVersion,
        List<string> problems,
        string? where)
    {
        var prefix = where is null ? string.Empty : $"{where}: ";

        foreach (var value in values)
        {
            if (blueprintVersion.FindInput(level, value.Name) is not { } input)
            {
                problems.Add(prefix + NotAnInput(value.Name, level, blueprintVersion));
                continue;
            }

            // Different mistakes, said differently: a path the blueprint opens to a spec is a developer's to set, a
            // closed one is nobody's, and an unbound one is the module's default.
            var verdict = input.SupplyAt(
                InputProvider.Environment,
                ValuePath.MemberPath(value.Name),
                (value.Expression as LiteralExpression)?.Json);

            if (verdict is { Refusal: SupplyRefusal.Closed, Binding: { } closed })
            {
                problems.Add(
                    $"{prefix}'{value.Name}' is answered by the blueprint and not open to override. "
                    + $"It resolves to {closed.Expression}.");
                continue;
            }

            if (verdict.Refusal == SupplyRefusal.OtherSide)
            {
                problems.Add(
                    $"{prefix}'{value.Name}' is the developer's to supply, on a spec version. An environment "
                    + "version sets only the inputs the blueprint opens to the environment.");
                continue;
            }

            if (verdict.Refusal == SupplyRefusal.Nobody)
            {
                problems.Add($"{prefix}'{value.Name}' is open to no side; the module's own default answers it.");
                continue;
            }

            if (value.Expression is SecretExpression && !input.TakesObjectAt(value.Name))
            {
                problems.Add($"{prefix}'{value.Name}' cannot take a secret: a secret is a reference the module mounts, an object, and its type takes none.");
                continue;
            }

            // Checked with the parts answered on their own in place, as the resolver builds the value.
            if (value.Expression is LiteralExpression { Json: var literal }
                && InputTypeCheck.Explain(input, value.Name, InputTypeCheck.WithParts(input, value, values) ?? literal) is { } mismatch)
                problems.Add($"{prefix}'{value.Name}': {mismatch}.");
        }
    }

    /// <summary>
    /// Checks that every required input open to the environment is answered: by a value, by the blueprint's own
    /// default, or by a slot dimension of the same name, which the resolver passes through.
    /// </summary>
    /// <remarks>
    /// A value for one member (<c>ingress.host</c>) counts as an answer to the input. The input's type decides whether
    /// the module needs the other members, and the literal check has already asked it.
    /// </remarks>
    private static void CheckAnswered(
        IReadOnlyList<InputValue> values,
        IReadOnlySet<string> dimensions,
        EnvironmentLevel level,
        EnvironmentBlueprintVersion blueprintVersion,
        List<string> problems,
        string? where)
    {
        var prefix = where is null ? string.Empty : $"{where}: ";

        var unanswered = blueprintVersion.InputsAt(level)
            .Where(input => input is { Required: true, Value: null }
                            && input.MaySupply(InputProvider.Environment)
                            && !dimensions.Contains(input.Name)
                            && !values.Any(value => ValuePath.Root(value.Name) == input.Name))
            .Select(input => $"'{input.Name}'")
            .ToList();

        if (unanswered.Count > 0)
        {
            problems.Add(
                $"{prefix}{string.Join(", ", unanswered)} {(unanswered.Count == 1 ? "is" : "are")} required, and "
                + $"the blueprint leaves {(unanswered.Count == 1 ? "it" : "them")} to the environment with no default.");
        }
    }

    /// <summary>
    /// Names the other level when the input belongs to it, because writing a slot's value on the version, or the
    /// reverse, is a more likely mistake than a misspelling.
    /// </summary>
    private static string NotAnInput(string name, EnvironmentLevel level, EnvironmentBlueprintVersion blueprintVersion)
    {
        var other = level == EnvironmentLevel.Foundation ? EnvironmentLevel.Slot : EnvironmentLevel.Foundation;

        var hint = blueprintVersion.FindInput(other, name) is null
            ? string.Empty
            : other == EnvironmentLevel.Slot
                ? " It is an input of the slot level, which each slot supplies."
                : " It is an input of the foundation, which the version supplies once for every slot.";

        var levelName = level == EnvironmentLevel.Foundation ? "foundation" : "slot level";

        return $"'{name}' is not an input of the blueprint's {levelName}.{hint}";
    }
}
