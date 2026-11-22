using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Versions;

public partial class NewVersionSheet : ComponentBase
{
    /// <summary>Every version, newest first, so an author can revive any of them on purpose.</summary>
    [Parameter] public IReadOnlyList<VersionSeed> Versions { get; set; } = [];

    /// <summary>The version in force, which is the one most worth changing.</summary>
    [Parameter] public Guid? StartFrom { get; set; }

    [Parameter] public string TagHelp { get; set; } = "What this version is called wherever it is pinned or shown.";

    /// <summary>What starting from a version copies, shown under the choice.</summary>
    [Parameter] public string CopiedHelp { get; set; } = "Everything it declares.";

    /// <summary>The targets a version may run on, where it names one. Null asks for none.</summary>
    [Parameter] public IReadOnlyList<TargetChoice>? Targets { get; set; }

    /// <summary>The target a version runs on, so the choice can follow the version started from.</summary>
    [Parameter] public Func<Guid, Guid?>? TargetOf { get; set; }

    /// <summary>The target offered to a draft started empty: the one an author would most often pick.</summary>
    [Parameter] public Guid? DefaultTarget { get; set; }

    [Parameter] public string TargetLabel { get; set; } = "Execution target";

    [Parameter] public string TargetHelp { get; set; } = "The account or cluster it runs against. Every version names one.";

    /// <summary>
    /// The blueprint versions a version may be built from, where it is built from one. Null asks for none.
    /// </summary>
    [Parameter] public IReadOnlyList<TargetChoice>? BuiltFrom { get; set; }

    /// <summary>
    /// The blueprint version a version is built from, so the choice can follow the version started from.
    /// </summary>
    [Parameter] public Func<Guid, Guid?>? BuiltFromOf { get; set; }

    /// <summary>
    /// The blueprint version offered to a draft started empty: the latest runnable one, where there is one.
    /// </summary>
    [Parameter] public Guid? DefaultBuiltFrom { get; set; }

    [Parameter] public string BuiltFromLabel { get; set; } = "Built from";

    [Parameter] public string BuiltFromHelp { get; set; } = "The blueprint version it is built from. Every version names one.";

    /// <summary>The page's command: the draft as the sheet holds it.</summary>
    [Parameter, EditorRequired] public Func<NewVersionRequest, Task<MutationOutcome>> Draft { get; set; } = null!;

    /// <summary>Called with the new draft's tag, so the page can open it.</summary>
    [Parameter] public Action<string>? OnDrafted { get; set; }
}
