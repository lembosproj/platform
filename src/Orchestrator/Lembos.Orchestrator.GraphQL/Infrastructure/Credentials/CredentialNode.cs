using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Automation.Webhooks;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Credentials;

// A credential is an interface with a type per credential type, each with its identity's own fields, and its origin an
// interface with a type per origin (ADR018). A reader asks for each with a fragment, so a field one type lacks is never
// offered as null on another. A field inherited from an interface carries no permission, so each type resolves its own.

/// <summary>What every credential resolves beyond its own row, whichever its type.</summary>
[InterfaceType<CredentialModel>]
public static partial class CredentialNode
{
    /// <summary>The group that owns a credential, whose subtree may present it.</summary>
    public static Task<GroupModel?> GetOwnerAsync([Parent] CredentialModel subject) =>
        throw new InvalidOperationException(
            $"{subject.GetType().Name} declares no 'owner' of its own; an inherited field carries no permission.");

    internal static async Task<GroupModel?> OwnerAsync(
        CredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(subject.OwnerId, cancellationToken);
}

/// <summary>A username and a token or password, presented over HTTPS.</summary>
[ObjectType<HttpsTokenCredentialModel>]
public static partial class HttpsTokenCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] HttpsTokenCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A private key, presented over SSH.</summary>
[ObjectType<SshKeyCredentialModel>]
public static partial class SshKeyCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] SshKeyCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A GitHub App, whose key never leaves the Orchestrator.</summary>
[ObjectType<GitHubAppCredentialModel>]
public static partial class GitHubAppCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] GitHubAppCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<GitLabTokenCredentialModel>]
public static partial class GitLabTokenCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] GitLabTokenCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<OktaTokenCredentialModel>]
public static partial class OktaTokenCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] OktaTokenCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<EntraAppCredentialModel>]
public static partial class EntraAppCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] EntraAppCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<AwsAccessKeyCredentialModel>]
public static partial class AwsAccessKeyCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] AwsAccessKeyCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>An AWS role, assumed for each session.</summary>
[ObjectType<AwsRoleCredentialModel>]
public static partial class AwsRoleCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] AwsRoleCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>The identity of the process a tool step happens in.</summary>
[ObjectType<AwsAmbientCredentialModel>]
public static partial class AwsAmbientCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] AwsAmbientCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<KubeConfigCredentialModel>]
public static partial class KubeConfigCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] KubeConfigCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A Kubernetes service account's token.</summary>
[ObjectType<KubeTokenCredentialModel>]
public static partial class KubeTokenCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] KubeTokenCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<KubeClientCertificateCredentialModel>]
public static partial class KubeClientCertificateCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] KubeClientCertificateCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<CloudflareApiTokenCredentialModel>]
public static partial class CloudflareApiTokenCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] CloudflareApiTokenCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>An Entra app's service principal and its client secret.</summary>
[ObjectType<AzureServicePrincipalCredentialModel>]
public static partial class AzureServicePrincipalCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] AzureServicePrincipalCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A managed identity the worker runs with.</summary>
[ObjectType<AzureAmbientCredentialModel>]
public static partial class AzureAmbientCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] AzureAmbientCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A Google service account and its key.</summary>
[ObjectType<GcpServiceAccountKeyCredentialModel>]
public static partial class GcpServiceAccountKeyCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] GcpServiceAccountKeyCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A Google service account the Orchestrator impersonates.</summary>
[ObjectType<GcpImpersonationCredentialModel>]
public static partial class GcpImpersonationCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] GcpImpersonationCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>The Google identity the worker runs as.</summary>
[ObjectType<GcpAmbientCredentialModel>]
public static partial class GcpAmbientCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] GcpAmbientCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A Slack app's bot token.</summary>
[ObjectType<SlackAppCredentialModel>]
public static partial class SlackAppCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] SlackAppCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<TeamsBotCredentialModel>]
public static partial class TeamsBotCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] TeamsBotCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

[ObjectType<SmtpRelayCredentialModel>]
public static partial class SmtpRelayCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] SmtpRelayCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);
}

/// <summary>A key the platform generated to sign one webhook's deliveries.</summary>
[ObjectType<SigningKeyCredentialModel>]
public static partial class SigningKeyCredentialNode
{
    /// <inheritdoc cref="CredentialNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] SigningKeyCredentialModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        CredentialNode.OwnerAsync(subject, groupById, cancellationToken);

    /// <summary>The webhook it signs for. Null for a caller who does not reach the webhook's group.</summary>
    [Operation<GetWebhooksBySigningKeyQuery>]
    public static async Task<WebhookModel?> GetWebhookAsync(
        [Parent] SigningKeyCredentialModel subject,
        IWebhookBySigningKeyIdDataLoader webhookBySigningKeyId,
        CancellationToken cancellationToken) =>
        await webhookBySigningKeyId.LoadAsync(subject.Id, cancellationToken);
}

/// <summary>Where a credential is declared, which decides who changes it. Read with a fragment per origin.</summary>
[InterfaceType<CredentialOriginModel>]
public static partial class CredentialOriginNode;

/// <summary>Registered in the Portal, and managed there.</summary>
[ObjectType<PortalOriginModel>]
public static partial class PortalOriginNode;

/// <summary>Declared in the installation's configuration, and changed only there.</summary>
[ObjectType<InstallationOriginModel>]
public static partial class InstallationOriginNode;
