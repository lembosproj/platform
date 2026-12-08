using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Versions;
using Lembos.Portal.Components.Workspace.Specs.Dialogs;
using MudBlazor;

namespace Lembos.Portal.Components.Workspace.Specs;

/// <summary>A blueprint version a spec draft may be built against, as the page that starts one knows it.</summary>
public sealed record BlueprintVersionChoice(Guid Id, string Tag, VersionStatus Status, bool IsRunnable);

/// <summary>
/// What the component's page and the resource's page give the spec sheets: the same sheets and the same commands, so
/// the two Versions tabs cannot drift apart. Each page keeps only its routes and its permissions.
/// </summary>
public static class SpecDrafting
{
    /// <summary>A section sheet's parameters: the subject the spec is reached by, and the draft.</summary>
    public static DialogParameters Sheet(Guid subjectId, bool isResource, ISpecVersionFields version) => new()
    {
        { nameof(SpecDraftSheet.SubjectId), subjectId },
        { nameof(SpecDraftSheet.IsResource), isResource },
        { nameof(SpecDraftSheet.VersionId), version.Id }
    };

    /// <summary>
    /// Starting a draft: a tag, the version it copies (the one in force, else the newest), and the blueprint version it
    /// is built against. The blueprint version follows the version copied, and is otherwise the blueprint's latest
    /// runnable one.
    /// </summary>
    public static DialogParameters NewVersion(
        IOrchestratorClient orchestrator,
        Guid specId,
        IReadOnlyList<ISpecVersionFields> versions,
        ISpecVersionFields? inForce,
        IReadOnlyList<BlueprintVersionChoice> blueprintVersions,
        Guid? latestRunnable,
        Action<string> onDrafted) => new()
    {
        { nameof(NewVersionSheet.Versions), (IReadOnlyList<VersionSeed>)[.. versions.Select(version => new VersionSeed(version.Id, version.VersionTag, version.Status))] },
        { nameof(NewVersionSheet.StartFrom), (inForce ?? versions.FirstOrDefault())?.Id },
        { nameof(NewVersionSheet.TagHelp), "The tag a deployment resolves through — 1.4.0, v2, 2026-01." },
        { nameof(NewVersionSheet.CopiedHelp), "Where it runs, its values and what it is built against." },
        {
            nameof(NewVersionSheet.BuiltFrom),
            (IReadOnlyList<TargetChoice>)[.. blueprintVersions.Select(version => new TargetChoice(version.Id,
                $"{version.Tag} · {StatusPresentation.Label(version.Status).ToLowerInvariant()}{(version.IsRunnable ? "" : " · not fetchable")}"))]
        },
        { nameof(NewVersionSheet.BuiltFromOf), (Func<Guid, Guid?>)(id => versions.FirstOrDefault(version => version.Id == id)?.BlueprintVersionId) },
        { nameof(NewVersionSheet.DefaultBuiltFrom), latestRunnable },
        { nameof(NewVersionSheet.BuiltFromLabel), "Built against" },
        { nameof(NewVersionSheet.BuiltFromHelp), "The blueprint version its values are read and checked against." },
        {
            nameof(NewVersionSheet.Draft),
            (Func<NewVersionRequest, Task<MutationOutcome>>)(async draft => MutationOutcome.From(
                await orchestrator.StartInstanceSpecDraft.ExecuteAsync(new StartInstanceSpecDraftInput
                {
                    Id = specId,
                    VersionTag = draft.Tag,
                    BlueprintVersionId = draft.BuiltFromId ?? Guid.Empty,
                    CopyFromVersionId = draft.CopyFrom,
                    Description = draft.Notes
                }), data => data.StartInstanceSpecDraft))
        },
        { nameof(NewVersionSheet.OnDrafted), onDrafted }
    };

    /// <param name="expectedConcurrencyToken">
    /// The spec's version as the page showed it when the sheet opened (ADR008).
    /// </param>
    public static DialogParameters Rename(
        IOrchestratorClient orchestrator, Guid specId, long? expectedConcurrencyToken, ISpecVersionFields version,
        Action<string> onRenamed) => new()
    {
        { nameof(RenameDraftSheet.CurrentTag), version.VersionTag },
        { nameof(RenameDraftSheet.Description), "The tag a deployment resolves through once this is published." },
        {
            nameof(RenameDraftSheet.Rename),
            (Func<string, Task<MutationOutcome>>)(async tag => MutationOutcome.From(
                await orchestrator.RenameInstanceSpecDraft.ExecuteAsync(
                    new RenameInstanceSpecDraftInput
                    {
                        Id = specId,
                        VersionId = version.Id,
                        VersionTag = tag,
                        ExpectedConcurrencyToken = expectedConcurrencyToken
                    }), data => data.RenameInstanceSpecDraft))
        },
        { nameof(RenameDraftSheet.OnRenamed), onRenamed }
    };

    public static DialogParameters Publish(IOrchestratorClient orchestrator, Guid specId, ISpecVersionFields version) => new()
    {
        { nameof(PublishDraftSheet.VersionTag), version.VersionTag },
        {
            nameof(PublishDraftSheet.Consequence),
            "Its content is frozen, and it becomes what anything deploying now reads. Correcting it later means publishing another version."
        },
        {
            nameof(PublishDraftSheet.Publish),
            (Func<Task<MutationOutcome>>)(async () => MutationOutcome.From(
                await orchestrator.PublishExistingInstanceSpecVersion.ExecuteAsync(
                    new PublishExistingInstanceSpecVersionInput { Id = specId, VersionId = version.Id }), data => data.PublishExistingInstanceSpecVersion))
        }
    };

    public static Func<Task<MutationOutcome>> Discard(IOrchestratorClient orchestrator, Guid specId, ISpecVersionFields version) =>
        async () => MutationOutcome.From(await orchestrator.DiscardInstanceSpecDraftVersion.ExecuteAsync(
            new DiscardInstanceSpecDraftVersionInput { Id = specId, VersionId = version.Id }), data => data.DiscardInstanceSpecDraftVersion);

    /// <param name="expectedConcurrencyToken">
    /// The spec's version as the page showed it when the sheet opened (ADR008).
    /// </param>
    public static Func<string?, Task<MutationOutcome>> Notes(
        IOrchestratorClient orchestrator, Guid specId, long? expectedConcurrencyToken, ISpecVersionFields version) =>
        async notes => MutationOutcome.From(await orchestrator.SetInstanceSpecDraftNotes.ExecuteAsync(
            new SetInstanceSpecDraftNotesInput
            {
                Id = specId,
                VersionId = version.Id,
                Description = notes,
                ExpectedConcurrencyToken = expectedConcurrencyToken
            }), data => data.SetInstanceSpecDraftNotes);

    /// <summary>The section a dialog key opens, its title word, and how wide its sheet is.</summary>
    public static (string Title, MaxWidth Width)? Section(string key) => key switch
    {
        SpecActs.BuiltAgainst => ("built against", MaxWidth.Small),
        SpecActs.Retention => ("retention", MaxWidth.Small),
        _ => null
    };
}
