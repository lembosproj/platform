using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using StrawberryShake;

namespace Lembos.Portal.Components.Shared.Docs;

/// <summary>What the Docs tab read: the documentation, the page open, or why it could not be read.</summary>
/// <param name="Documentation">Null where no source was ever set.</param>
/// <param name="Page">The page asked for, or the first; null where the snapshot has no such page.</param>
public sealed record DocumentationRead(string? Error, IDocumentationFields? Documentation, IDocumentationPageFields? Page)
{
    public static DocumentationRead Failed(string error) => new(error, null, null);
}

/// <summary>The source a person sets in the sheet. An empty repository removes it.</summary>
public sealed record DocumentationSourceDraft(string? Repository, string? Ref, string? Folder);

/// <summary>
/// One type of entity with documentation, as the Docs tab reads and changes it: each through its own fields and its own
/// mutations, under its own permissions, so the tab is drawn the same way for every type.
/// </summary>
public sealed record DocumentedEntity(
    string Noun,
    string WritePermission,
    Func<IOrchestratorClient, Guid, string?, string, CancellationToken, Task<DocumentationRead>> Read,
    Func<IOrchestratorClient, Guid, DocumentationSourceDraft, Task<MutationOutcome>> SetSource,
    Func<IOrchestratorClient, Guid, CancellationToken, Task<MutationOutcome>> Refresh)
{
    public static readonly DocumentedEntity BusinessDomain = new(
        "business domain", PermissionNames.CatalogDomainsWrite,
        async (orchestrator, id, path, href, ct) => From(
            await orchestrator.GetBusinessDomainDocumentation.ExecuteAsync(id, path, href, ct),
            data => data.BusinessDomain is { } found ? (found.Documentation, found.DocumentationPage) : null),
        async (orchestrator, id, draft) => MutationOutcome.From(
            await orchestrator.SetBusinessDomainDocumentationSource.ExecuteAsync(new SetBusinessDomainDocumentationSourceInput
            {
                Id = id,
                Repository = draft.Repository,
                Ref = draft.Ref,
                Folder = draft.Folder
            }),
            data => data.SetBusinessDomainDocumentationSource),
        async (orchestrator, id, ct) => MutationOutcome.From(
            await orchestrator.RefreshBusinessDomainDocumentation.ExecuteAsync(id, ct),
            data => data.RefreshBusinessDomainDocumentation));

    public static readonly DocumentedEntity SoftwareSystem = new(
        "software system", PermissionNames.CatalogSystemsWrite,
        async (orchestrator, id, path, href, ct) => From(
            await orchestrator.GetSoftwareSystemDocumentation.ExecuteAsync(id, path, href, ct),
            data => data.SoftwareSystem is { } found ? (found.Documentation, found.DocumentationPage) : null),
        async (orchestrator, id, draft) => MutationOutcome.From(
            await orchestrator.SetSoftwareSystemDocumentationSource.ExecuteAsync(new SetSoftwareSystemDocumentationSourceInput
            {
                Id = id,
                Repository = draft.Repository,
                Ref = draft.Ref,
                Folder = draft.Folder
            }),
            data => data.SetSoftwareSystemDocumentationSource),
        async (orchestrator, id, ct) => MutationOutcome.From(
            await orchestrator.RefreshSoftwareSystemDocumentation.ExecuteAsync(id, ct),
            data => data.RefreshSoftwareSystemDocumentation));

    public static readonly DocumentedEntity Component = new(
        "component", PermissionNames.CatalogComponentsWrite,
        async (orchestrator, id, path, href, ct) => From(
            await orchestrator.GetComponentDocumentation.ExecuteAsync(id, path, href, ct),
            data => data.Component is { } found ? (found.Documentation, found.DocumentationPage) : null),
        async (orchestrator, id, draft) => MutationOutcome.From(
            await orchestrator.SetComponentDocumentationSource.ExecuteAsync(new SetComponentDocumentationSourceInput
            {
                Id = id,
                Repository = draft.Repository,
                Ref = draft.Ref,
                Folder = draft.Folder
            }),
            data => data.SetComponentDocumentationSource),
        async (orchestrator, id, ct) => MutationOutcome.From(
            await orchestrator.RefreshComponentDocumentation.ExecuteAsync(id, ct),
            data => data.RefreshComponentDocumentation));

    public static readonly DocumentedEntity Api = new(
        "API", PermissionNames.CatalogApisWrite,
        async (orchestrator, id, path, href, ct) => From(
            await orchestrator.GetApiDocumentation.ExecuteAsync(id, path, href, ct),
            data => data.Api is { } found ? (found.Documentation, found.DocumentationPage) : null),
        async (orchestrator, id, draft) => MutationOutcome.From(
            await orchestrator.SetApiDocumentationSource.ExecuteAsync(new SetApiDocumentationSourceInput
            {
                Id = id,
                Repository = draft.Repository,
                Ref = draft.Ref,
                Folder = draft.Folder
            }),
            data => data.SetApiDocumentationSource),
        async (orchestrator, id, ct) => MutationOutcome.From(
            await orchestrator.RefreshApiDocumentation.ExecuteAsync(id, ct),
            data => data.RefreshApiDocumentation));

    public static readonly DocumentedEntity Resource = new(
        "resource", PermissionNames.CatalogResourcesWrite,
        async (orchestrator, id, path, href, ct) => From(
            await orchestrator.GetResourceDocumentation.ExecuteAsync(id, path, href, ct),
            data => data.Resource is { } found ? (found.Documentation, found.DocumentationPage) : null),
        async (orchestrator, id, draft) => MutationOutcome.From(
            await orchestrator.SetResourceDocumentationSource.ExecuteAsync(new SetResourceDocumentationSourceInput
            {
                Id = id,
                Repository = draft.Repository,
                Ref = draft.Ref,
                Folder = draft.Folder
            }),
            data => data.SetResourceDocumentationSource),
        async (orchestrator, id, ct) => MutationOutcome.From(
            await orchestrator.RefreshResourceDocumentation.ExecuteAsync(id, ct),
            data => data.RefreshResourceDocumentation));

    public static readonly DocumentedEntity Blueprint = new(
        "blueprint", PermissionNames.InfrastructureBlueprintsWrite,
        async (orchestrator, id, path, href, ct) => From(
            await orchestrator.GetBlueprintDocumentation.ExecuteAsync(id, path, href, ct),
            data => data.Blueprint is { } found ? (found.Documentation, found.DocumentationPage) : null),
        async (orchestrator, id, draft) => MutationOutcome.From(
            await orchestrator.SetBlueprintDocumentationSource.ExecuteAsync(new SetBlueprintDocumentationSourceInput
            {
                Id = id,
                Repository = draft.Repository,
                Ref = draft.Ref,
                Folder = draft.Folder
            }),
            data => data.SetBlueprintDocumentationSource),
        async (orchestrator, id, ct) => MutationOutcome.From(
            await orchestrator.RefreshBlueprintDocumentation.ExecuteAsync(id, ct),
            data => data.RefreshBlueprintDocumentation));

    /// <summary>The read, or the error that stopped it. An entity that is gone reads as one with no documentation.</summary>
    private static DocumentationRead From<TData>(
        IOperationResult<TData> result,
        Func<TData, (IDocumentationFields? Documentation, IDocumentationPageFields? Page)?> pick)
        where TData : class
    {
        if (result.IsErrorResult())
            return DocumentationRead.Failed(result.Errors[0].Message);

        return result.Data is { } data && pick(data) is var (documentation, page)
            ? new DocumentationRead(null, documentation, page)
            : new DocumentationRead(null, null, null);
    }
}
