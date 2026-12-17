using System.Text.Json;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Infrastructure.Credentials;

internal static class CredentialHandlers
{
    internal const string EntityType = "Credential";

    internal static string Describe(Credential credential) => credential.Name.ToString();

    internal static ValueTask<Credential> LoadAsync(
        ICredentialRepository repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct) =>
        OwnedEntities.LoadReachableAsync(repository.GetAsync, ownership, id, EntityType, Describe, ct);

    /// <summary>The secret, encrypted — or null for a type that holds none.</summary>
    internal static ProtectedSecret? Protect(
        ICredentialProtector protector, CredentialIdentity identity, string? secret, string? passphrase) =>
        CredentialMaterial.For(identity, secret, passphrase) is { } material ? protector.Protect(material) : null;

    /// <summary>
    /// The targets still in service that authenticate with <paramref name="credential"/>. A change to the credential
    /// has to keep working for them, and is checked against them (ADR011).
    /// </summary>
    /// <remarks>A decommissioned target is issued no session, so it never blocks a change.</remarks>
    internal static async ValueTask<IReadOnlyList<ExecutionTarget>> TargetsNamingAsync(
        IExecutionTargetRepository targets, Credential credential, CancellationToken ct) =>
        credential.TargetMethod is null
            ? []
            : (await targets.GetNamingCredentialAsync(credential.Id, ct))
                .Where(target => target.Status != ExecutionTargetStatus.Decommissioned)
                .ToList();

    /// <summary>Asks every target in service that names <paramref name="credential"/> to be checked again.</summary>
    /// <returns>How many were asked.</returns>
    internal static async ValueTask<int> CheckTargetsAsync(
        IExecutionTargetRepository targets, Credential credential, Guid? actorId, CancellationToken ct)
    {
        var naming = await TargetsNamingAsync(targets, credential, ct);

        foreach (var target in naming)
        {
            target.RequestCheck(actorId);
            targets.Update(target);
        }

        return naming.Count;
    }

    internal static string List(IEnumerable<ExecutionTarget> targets) =>
        string.Join(", ", targets.Select(target => $"'{target.Name}'"));

    /// <summary>
    /// Refuses a prefix another credential already opens. Two would make the most specific match a tie, and which
    /// secret a fetch presented would then depend on row order.
    /// </summary>
    /// <remarks>
    /// Checked here rather than by an index, because a credential's prefixes are one converted column that no index can
    /// see into. A prefix that covers another is not refused. A repository-specific prefix inside an organisation-wide
    /// one is how a repository gets a credential of its own.
    /// </remarks>
    internal static async ValueTask EnsurePrefixesAreFreeAsync(
        ICredentialRepository repository,
        BlueprintArtifactSourceType sourceType,
        CredentialType credentialType,
        IEnumerable<string> urlPrefixes,
        Guid? exceptId,
        CancellationToken ct)
    {
        var wanted = CredentialSourceAccess.NormalizePrefixes(sourceType, credentialType, urlPrefixes);

        foreach (var credential in await repository.GetOpeningAsync(sourceType, ct))
        {
            if (credential.Id == exceptId)
                continue;

            if (credential.SourceAccessFor(sourceType)?.UrlPrefixes
                    .FirstOrDefault(taken => wanted.Contains(taken, StringComparer.OrdinalIgnoreCase)) is { } clash)
            {
                throw new OrchestratorDomainException(
                    credential.IsDeclared
                        ? $"'{credential.Name}' already opens {clash}, as the installation declares. Use a longer prefix "
                          + "to give a repository a credential of its own."
                        : $"'{credential.Name}' already opens {clash}. Change that credential, or use a longer prefix to "
                          + "give a repository a credential of its own.");
            }
        }
    }

    /// <summary>
    /// Writes the audit row that answers "who obtained this credential, and for what". The row is written before the
    /// secret is returned, as a session's row is. It is written even when issuing is refused, because that is worth
    /// knowing too.
    /// </summary>
    internal static void AuditIssue(
        IAuditLogRepository auditLog,
        Guid? principalId,
        Credential credential,
        CredentialPurpose purpose,
        string address,
        string? reason,
        Guid? blueprintVersionId = null) =>
        auditLog.Add(new AuditLog(
            credential.Id,
            InfrastructureEntityTypes.Credential,
            "credential-issued",
            principalId,
            correlationId: null,
            payload: JsonSerializer.Serialize(new
            {
                credential = credential.Name.ToString(),
                purpose = purpose.ToString(),
                blueprintVersionId,
                source = address,
                reason
            }),
            description: EventWording.Because($"Issued for {EventWording.Term(purpose.ToString())} at {address}", reason),
            entityName: credential.Name.ToString()));
}

/// <summary>
/// Registers how the platform proves who it is, such as a token, a GitHub App's key or an SSH key. It can also set the
/// first type of source that the credential opens.
/// </summary>
/// <param name="Credential">
/// The credential, as a member named for its type, with that type's fields and its secret. The secret is encrypted when
/// it arrives, and it can never be read through the API.
/// </param>
/// <param name="SourceType">
/// The type of source it opens, given together with <paramref name="UrlPrefixes"/>.
/// </param>
/// <param name="UrlPrefixes">
/// Every source whose address starts with one of these, at a path boundary, is fetched with this credential. When
/// several credentials match, the most specific prefix wins.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureCredentialsWrite)]
public sealed record RegisterCredentialCommand(
    string Name,
    Guid OwnerId,
    CredentialInput Credential,
    string? Description = null,
    [property: AcceptedValues(typeof(BlueprintArtifactSourceType))] string? SourceType = null,
    IReadOnlyList<string>? UrlPrefixes = null) : ICommand<RegisterCredentialCommand>;

internal sealed class RegisterCredentialCommandHandler(
    ICredentialRepository repository,
    ICredentialProtector protector,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RegisterCredentialCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RegisterCredentialCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);
        var (identity, secret, passphrase) = CredentialInputMapping.ToCredential(request.Credential);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);

        if (await repository.GetByNameAsync(name.ToString(), cancellationToken) is not null)
            throw new OrchestratorDomainException($"A credential named '{name}' already exists.");

        var credential = Credential.Register(
            name,
            identity,
            CredentialHandlers.Protect(protector, identity, secret, passphrase),
            request.OwnerId,
            request.Description,
            actorId);

        if (request.UrlPrefixes is { Count: > 0 } prefixes)
        {
            var sourceType = RequestMapping.ToEnum<BlueprintArtifactSourceType>(
                request.SourceType ?? string.Empty, "source type");

            await CredentialHandlers.EnsurePrefixesAreFreeAsync(
                repository, sourceType, identity.Type, prefixes, exceptId: null, cancellationToken);

            credential.ReplaceSourceAccess(sourceType, prefixes, actorId);
        }

        repository.Add(credential);
        return credential.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureCredentialsWrite)]
public sealed record RenameCredentialCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameCredentialCommand>, IExpectsConcurrencyToken;

internal sealed class RenameCredentialCommandHandler(
    ICredentialRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameCredentialCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameCredentialCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var credential = await CredentialHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        if (await repository.GetByNameAsync(name.ToString(), cancellationToken) is { } existing
            && existing.Id != credential.Id)
        {
            throw new OrchestratorDomainException($"A credential named '{name}' already exists.");
        }

        credential.Rename(name, actorId);
        repository.Update(credential);
        return credential.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureCredentialsWrite)]
public sealed record UpdateCredentialDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateCredentialDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateCredentialDescriptionCommandHandler(
    ICredentialRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateCredentialDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateCredentialDescriptionCommand request, CancellationToken cancellationToken)
    {
        var credential = await CredentialHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        credential.UpdateDescription(request.Description, principal.RequirePrincipalId());
        repository.Update(credential);
        return credential.Id;
    }
}

/// <summary>
/// Replaces the secret together with who it authenticates as, and checks every use of it again. For a credential that
/// targets authenticate with, this includes every target that names it.
/// </summary>
/// <param name="Credential">
/// The credential as it now is. It is a member of the credential's own type, because a rotation keeps the type.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureCredentialsWrite)]
public sealed record RotateCredentialCommand(Guid Id, CredentialInput Credential) : ICommand<RotateCredentialCommand>;

internal sealed class RotateCredentialCommandHandler(
    ICredentialRepository repository,
    IExecutionTargetRepository targets,
    ICredentialProtector protector,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RotateCredentialCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RotateCredentialCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var credential = await CredentialHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        // Its cloud is the one it was issued in, which a rotation never changes; the domain refuses another type.
        var (identity, secret, passphrase) =
            CredentialInputMapping.ToCredential(request.Credential, credential.Identity.CloudName);

        credential.Rotate(identity, CredentialHandlers.Protect(protector, identity, secret, passphrase), actorId);

        await CredentialHandlers.CheckTargetsAsync(targets, credential, actorId, cancellationToken);

        repository.Update(credential);
        return credential.Id;
    }
}

/// <summary>
/// Sets where the credential opens one type of source, and leaves its secret as it is. With no prefixes, the
/// credential stops opening that type at all.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureCredentialsWrite)]
public sealed record SetCredentialSourceAccessCommand(
    Guid Id,
    [property: AcceptedValues(typeof(BlueprintArtifactSourceType))] string SourceType,
    IReadOnlyList<string> UrlPrefixes,
    long? ExpectedConcurrencyToken = null) : ICommand<SetCredentialSourceAccessCommand>, IExpectsConcurrencyToken;

internal sealed class SetCredentialSourceAccessCommandHandler(
    ICredentialRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetCredentialSourceAccessCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        SetCredentialSourceAccessCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var credential = await CredentialHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        var sourceType = RequestMapping.ToEnum<BlueprintArtifactSourceType>(request.SourceType, "source type");

        await CredentialHandlers.EnsurePrefixesAreFreeAsync(
            repository, sourceType, credential.Type, request.UrlPrefixes, credential.Id, cancellationToken);

        credential.ReplaceSourceAccess(sourceType, request.UrlPrefixes, actorId);
        repository.Update(credential);
        return credential.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureCredentialsWrite)]
public sealed record ChangeCredentialOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeCredentialOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeCredentialOwnerCommandHandler(
    ICredentialRepository repository,
    IExecutionTargetRepository targets,
    IGroupReader groups,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeCredentialOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeCredentialOwnerCommand request, CancellationToken cancellationToken)
    {
        var credential = await CredentialHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        credential.EnsureManagedHere();

        // A webhook stays with its group, and so does the key it signs with: moved, it would be another group's secret
        // signing this group's events (ADR020).
        if (credential.Type == CredentialType.SigningKey)
            throw new OrchestratorDomainException($"'{credential.Name}' signs a webhook's requests and belongs to the webhook's group.");

        await ownership.EnsureReachesAsync(request.OwnerId, credential.Name.ToString(), cancellationToken);

        // A credential is for its owner's subtree (ADR011): moved below a target that names it, that target would be
        // refused its next session with nothing on its page to say why.
        var stranded = new List<ExecutionTarget>();
        foreach (var target in await CredentialHandlers.TargetsNamingAsync(targets, credential, cancellationToken))
        {
            if (!(await groups.GetAncestorIdsAsync(target.OwnerId, cancellationToken)).Contains(request.OwnerId))
                stranded.Add(target);
        }

        if (stranded.Count > 0)
        {
            throw new OrchestratorDomainException(
                $"{CredentialHandlers.List(stranded)} authenticate with '{credential.Name}', and that group does not "
                + "reach them. Give them another credential first, or choose a group above them.");
        }

        credential.ChangeOwner(request.OwnerId, principal.PrincipalId);
        repository.Update(credential);
        return credential.Id;
    }
}

/// <summary>
/// Removes a credential and what it opens. Sources it covered are then fetched with the next most specific
/// credential, or anonymously. It is refused while a target in service authenticates with it, because no other
/// credential would authenticate that target.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureCredentialsWrite)]
public sealed record RemoveCredentialCommand(Guid Id) : ICommand<RemoveCredentialCommand>;

internal sealed class RemoveCredentialCommandHandler(
    ICredentialRepository repository,
    IExecutionTargetRepository targets,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RemoveCredentialCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveCredentialCommand request, CancellationToken cancellationToken)
    {
        var credential = await CredentialHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        // Its webhook would go on posting with a key nobody can issue; it goes when the webhook does.
        if (credential.Type == CredentialType.SigningKey)
            throw new OrchestratorDomainException($"'{credential.Name}' signs a webhook's requests. Remove the webhook, and its key goes with it.");

        if (await CredentialHandlers.TargetsNamingAsync(targets, credential, cancellationToken) is { Count: > 0 } naming)
        {
            throw new OrchestratorDomainException(
                $"{CredentialHandlers.List(naming)} authenticate with '{credential.Name}'. Give them another credential "
                + "first.");
        }

        credential.Remove(principal.RequirePrincipalId());
        repository.Remove(credential);
        return credential.Id;
    }
}

// ── Using a credential ──
//
// One command per purpose, each under the internal permission of the use it serves (ADR018): which secrets a machine
// can obtain is which of these its role holds, rather than data on one request any holder could vary. Each is named
// by what it is for, never by a credential or a URL — the Orchestrator picks the credential, so a caller can only
// obtain one for something the platform itself records, and the audit row on the credential says what.

/// <summary>
/// What fetching a blueprint version's artifact authenticates with. Null when no credential opens its source, and the
/// fetch then goes on without one.
/// </summary>
/// <remarks>
/// Ownership reach is not checked here, unlike when a target session is issued. The agent fetches whatever module or
/// chart a group or a check names, whoever owns the credential that opens it. Ownership decides who may manage a
/// credential. Its prefixes decide which sources it opens.
/// </remarks>
/// <param name="SlotLevel">
/// True for the artifact at the version's slot level, which each slot builds, rather than the version's own artifact.
/// </param>
/// <param name="Candidate">
/// True for the source that a draft's author proposed and a check has not found yet, rather than the source the version
/// holds. This is still the Orchestrator's own record of a coordinate. A credential is never issued for a coordinate
/// that a caller supplies.
/// </param>
[RequiresPermission(InternalPermissionNames.Execution.SourceCredentials)]
public sealed record IssueSourceCredentialCommand(
    Guid BlueprintVersionId,
    bool SlotLevel = false,
    bool Candidate = false,
    string? Reason = null) : ICommand<IssueSourceCredentialCommand, CredentialAccess?>;

internal sealed class IssueSourceCredentialCommandHandler(
    IBlueprintReader blueprints,
    ICredentialRepository repository,
    ICredentialBroker broker,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal)
    : IRequestHandler<IssueSourceCredentialCommand, ValueTask<CredentialAccess?>>
{
    public async ValueTask<CredentialAccess?> Handle(IssueSourceCredentialCommand request, CancellationToken cancellationToken)
    {
        var version = await blueprints.GetVersionByIdAsync(request.BlueprintVersionId, cancellationToken)
            ?? throw new NotFoundException("Blueprint Version", request.BlueprintVersionId);

        var source = request.Candidate
            ? version.CandidateSource
              ?? throw new OrchestratorDomainException(
                  $"Version '{version.VersionTag}' has no source waiting on a check.")
            : (request.SlotLevel ? version.ToolAt(EnvironmentLevel.Slot) : version.Tool)?.Source
              ?? throw new OrchestratorDomainException(
                  $"Version '{version.VersionTag}' names no artifact at that level.");

        var credentials = await repository.GetOpeningAsync(source.Type, cancellationToken);

        if (Credential.MostSpecificFor(credentials, source) is not { } credential)
            return null;

        var address = SourceAddress.Normalize(source.Address);

        CredentialHandlers.AuditIssue(
            auditLog, principal.PrincipalId, credential, CredentialPurpose.SourceAccess, address, request.Reason,
            version.Id);

        return await broker.IssueForSourceAsync(credential, source.Type, address, cancellationToken);
    }
}

/// <summary>
/// What a documentation read checks out its repository with. Null when no credential opens the repository, and the read
/// then goes on without one.
/// </summary>
/// <remarks>
/// The same credentials and prefixes as a blueprint's source (ADR018): a repository the platform can open for a
/// blueprint, it can open for documentation. It is named by the read, never by a URL, so a caller obtains a credential
/// only for a source an entity's documentation records, and only while that read runs.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.SourceCredentials)]
public sealed record IssueDocumentationCredentialCommand(Guid DocumentationId, Guid ReadId, string? Reason = null)
    : ICommand<IssueDocumentationCredentialCommand, CredentialAccess?>;

internal sealed class IssueDocumentationCredentialCommandHandler(
    IDocumentationReader documentation,
    ICredentialRepository repository,
    ICredentialBroker broker,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal)
    : IRequestHandler<IssueDocumentationCredentialCommand, ValueTask<CredentialAccess?>>
{
    public async ValueTask<CredentialAccess?> Handle(IssueDocumentationCredentialCommand request, CancellationToken cancellationToken)
    {
        var read = await documentation.GetByIdAsync(request.DocumentationId, cancellationToken)
                   ?? throw new NotFoundException("Documentation", request.DocumentationId);

        if (read.ReadId != request.ReadId || read.Source is null)
            throw new OrchestratorDomainException("This documentation read is no longer running, so nothing is issued for it.");

        var source = read.Source.ToGitSource();
        var credentials = await repository.GetOpeningAsync(source.Type, cancellationToken);

        if (Credential.MostSpecificFor(credentials, source) is not { } credential)
            return null;

        var address = SourceAddress.Normalize(source.Address);

        CredentialHandlers.AuditIssue(
            auditLog, principal.PrincipalId, credential, CredentialPurpose.SourceAccess, address,
            request.Reason ?? $"documentation of the {read.Subject.Type}");

        return await broker.IssueForSourceAsync(credential, source.Type, address, cancellationToken);
    }
}

/// <summary>
/// The directory's credential — the one the installation names — narrowed to reading members.
/// </summary>
/// <remarks>
/// Refused rather than answered with null, unlike a source with no credential. A directory cannot be read
/// anonymously, and the message that the sync fails with says what to configure.
/// </remarks>
/// <param name="Organization">The GitHub organisation whose members are read.</param>
[RequiresPermission(InternalPermissionNames.Directory.Credential)]
public sealed record IssueDirectoryCredentialCommand(string? Organization = null, string? Reason = null)
    : ICommand<IssueDirectoryCredentialCommand, TokenAccess?>;

internal sealed class IssueDirectoryCredentialCommandHandler(
    ICredentialRepository repository,
    ICredentialBroker broker,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal)
    : IRequestHandler<IssueDirectoryCredentialCommand, ValueTask<TokenAccess?>>
{
    public async ValueTask<TokenAccess?> Handle(IssueDirectoryCredentialCommand request, CancellationToken cancellationToken)
    {
        var credential = await repository.GetReadingDirectoryAsync(cancellationToken)
            ?? throw new OrchestratorDomainException(
                "No credential reads the directory. platform:directory:credential names the installation credential "
                + "it is read with.");

        CredentialHandlers.AuditIssue(
            auditLog, principal.PrincipalId, credential, CredentialPurpose.Directory,
            request.Organization is { Length: > 0 } organization ? organization : "the directory", request.Reason);

        return await broker.IssueForDirectoryAsync(credential, request.Organization, cancellationToken);
    }
}

/// <summary>
/// The Slack app's bot token or a token for the Teams bot, for a post that the Worker is about to make. It is the one
/// that posts to the named channel.
/// </summary>
/// <remarks>Refused when none is named, as the directory's credential is. Nothing can be posted anonymously.</remarks>
/// <param name="Channel">The channel posted to.</param>
[RequiresPermission(InternalPermissionNames.Notifications.ChatCredential)]
public sealed record IssueChatCredentialCommand([property: AcceptedValues("SLACK", "TEAMS")] string Channel, string? Reason = null)
    : ICommand<IssueChatCredentialCommand, CredentialAccess?>;

internal sealed class IssueChatCredentialCommandHandler(
    ICredentialRepository repository,
    ICredentialBroker broker,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal)
    : IRequestHandler<IssueChatCredentialCommand, ValueTask<CredentialAccess?>>
{
    public async ValueTask<CredentialAccess?> Handle(IssueChatCredentialCommand request, CancellationToken cancellationToken)
    {
        var channel = RequestMapping.ToPostingChannel(request.Channel);

        var credential = channel == NotificationChannel.Teams
            ? await repository.GetTeamsBotAsync(cancellationToken)
              ?? throw new OrchestratorDomainException(
                  "No credential posts notifications to Teams. A TeamsBot installation credential marked "
                  + "uses:notifications does.")
            : await repository.GetSlackAppAsync(cancellationToken)
              ?? throw new OrchestratorDomainException(
                  "No credential posts notifications to Slack. A SlackApp installation credential marked "
                  + "uses:notifications does.");

        CredentialHandlers.AuditIssue(
            auditLog, principal.PrincipalId, credential, CredentialPurpose.Notifications, channel.ToString(), request.Reason);

        return await broker.IssueForNotificationsAsync(credential, cancellationToken);
    }
}

/// <summary>
/// The mail relay, for a message the Worker is about to send — a notification, a code, or Identity's account mail.
/// </summary>
/// <remarks>Refused when none is named, as the Slack app's credential is.</remarks>
[RequiresPermission(InternalPermissionNames.Notifications.MailRelay)]
public sealed record IssueMailRelayCommand(string? Reason = null) : ICommand<IssueMailRelayCommand, MailRelayAccess?>;

internal sealed class IssueMailRelayCommandHandler(
    ICredentialRepository repository,
    ICredentialBroker broker,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal)
    : IRequestHandler<IssueMailRelayCommand, ValueTask<MailRelayAccess?>>
{
    public async ValueTask<MailRelayAccess?> Handle(IssueMailRelayCommand request, CancellationToken cancellationToken)
    {
        var credential = await repository.GetSendingMailAsync(cancellationToken)
            ?? throw new OrchestratorDomainException(
                "No credential sends the platform's mail. An SmtpRelay installation credential marked uses:mail does.");

        CredentialHandlers.AuditIssue(
            auditLog, principal.PrincipalId, credential, CredentialPurpose.Mail, "mail", request.Reason);

        return broker.IssueForMail(credential);
    }
}

/// <summary>
/// A webhook's signing key — and the key before it while it still signs — for a request the Worker is about to sign
/// (ADR020).
/// </summary>
/// <remarks>
/// The webhook names the key. So a caller can only obtain a key that a webhook recorded by the platform signs with.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Webhooks.SigningKey)]
public sealed record IssueWebhookSigningKeyCommand(Guid WebhookId, string? Reason = null)
    : ICommand<IssueWebhookSigningKeyCommand, SigningKeyAccess?>;

internal sealed class IssueWebhookSigningKeyCommandHandler(
    IWebhookReader webhooks,
    ICredentialRepository repository,
    ICredentialBroker broker,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal)
    : IRequestHandler<IssueWebhookSigningKeyCommand, ValueTask<SigningKeyAccess?>>
{
    public async ValueTask<SigningKeyAccess?> Handle(IssueWebhookSigningKeyCommand request, CancellationToken cancellationToken)
    {
        var webhook = await webhooks.GetAsync(request.WebhookId, cancellationToken)
            ?? throw new NotFoundException("Webhook", request.WebhookId);
        var credential = await repository.GetAsync(webhook.SigningKeyId, cancellationToken)
            ?? throw new OrchestratorDomainException($"The webhook {webhook.Name} has no signing key. Remove it and add it again.");

        if (!credential.Allows(CredentialPurpose.Webhook))
            throw new OrchestratorDomainException($"'{credential.Name}' is not a webhook's signing key.");

        CredentialHandlers.AuditIssue(
            auditLog, principal.PrincipalId, credential, CredentialPurpose.Webhook, webhook.Url, request.Reason);

        return broker.IssueForWebhook(credential);
    }
}

// ── Checking a credential ──

/// <summary>
/// Asks for the credential to be presented again to its issuer and wherever it is used. This is useful, for example,
/// after a token was revoked upstream, which nothing here would otherwise notice.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureCredentialsWrite)]
public sealed record RequestCredentialCheckCommand(Guid Id) : ICommand<RequestCredentialCheckCommand>;

internal sealed class RequestCredentialCheckCommandHandler(
    ICredentialRepository repository,
    IExecutionTargetRepository targets,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RequestCredentialCheckCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RequestCredentialCheckCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var credential = await CredentialHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        credential.RequestCheck(actorId);

        // The targets that name it are uses too, each recording its own answer (ADR011).
        await CredentialHandlers.CheckTargetsAsync(targets, credential, actorId, cancellationToken);

        repository.Update(credential);
        return credential.Id;
    }
}

/// <summary>
/// Records whether a credential was accepted where it is used. It is an observation, so it is accepted whoever owns
/// the credential.
/// </summary>
/// <param name="Purpose">The purpose the check was for.</param>
/// <param name="SourceType">For source access, the type of source checked.</param>
/// <param name="Step">The check step this answers. Null when other work found the result.</param>
[RequiresPermission(InternalPermissionNames.Checks.Record)]
public sealed record RecordCredentialVerificationCommand(
    Guid Id,
    [property: AcceptedValues(typeof(CredentialPurpose))] string Purpose,
    [property: AcceptedValues(typeof(VerificationStatus))] string Status,
    [property: AcceptedValues(typeof(BlueprintArtifactSourceType))] string? SourceType = null,
    string? Message = null,
    WorkflowStepRef? Step = null) : ICommand<RecordCredentialVerificationCommand>;

internal sealed class RecordCredentialVerificationCommandHandler(
    ICredentialRepository repository,
    CheckStepResolver steps,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<RecordCredentialVerificationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RecordCredentialVerificationCommand request,
        CancellationToken cancellationToken)
    {
        var credential = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(CredentialHandlers.EntityType, request.Id);

        var status = RequestMapping.ToEnum<VerificationStatus>(request.Status, "verification status");
        var check = await steps.OpenAsync(request.Step, credential.ToRef(), cancellationToken);

        switch (RequestMapping.ToEnum<CredentialPurpose>(request.Purpose, "purpose"))
        {
            case CredentialPurpose.SourceAccess:
                credential.RecordSourceAccessVerification(
                    RequestMapping.ToEnum<BlueprintArtifactSourceType>(request.SourceType ?? string.Empty, "source type"),
                    status,
                    request.Message,
                    clock.GetUtcNow(),
                    check?.AskedUpTo,
                    check?.Execution.Id);
                check?.Complete(new ProbeSourceAccessReport(status, request.Message), principal.PrincipalId);
                break;
        }

        repository.Update(credential);
        return credential.Id;
    }
}

/// <summary>
/// Records what reading the directory found, in a sync's whole read or in a check's read. It is recorded on the
/// credential that the directory is read with (ADR010). It is an observation, so it is accepted whoever owns the
/// credential.
/// </summary>
/// <remarks>
/// The credential is found by its use rather than named in the request. So a sync that could not even be issued a
/// token, because the broker refused the credential, records that too, against whichever credential the directory is
/// read with. Where no credential reads the directory, nothing is recorded.
/// </remarks>
/// <param name="RosterSize">How many people a whole read listed.</param>
/// <param name="Step">The check step this answers. Null for a sync's read.</param>
/// <returns>The credential's id, or null when no credential reads the directory.</returns>
[RequiresPermission(InternalPermissionNames.Directory.Reads)]
public sealed record RecordDirectoryReadCommand(
    [property: AcceptedValues(typeof(VerificationStatus))] string Status,
    string? Message = null,
    int? RosterSize = null,
    WorkflowStepRef? Step = null) : ICommand<RecordDirectoryReadCommand, Guid?>;

internal sealed class RecordDirectoryReadCommandHandler(
    ICredentialRepository repository,
    CheckStepResolver steps,
    ICurrentPrincipal principal,
    TimeProvider clock)
    : IRequestHandler<RecordDirectoryReadCommand, ValueTask<Guid?>>
{
    public async ValueTask<Guid?> Handle(RecordDirectoryReadCommand request, CancellationToken cancellationToken)
    {
        if (await repository.GetReadingDirectoryAsync(cancellationToken) is not { } credential)
            return null;

        var status = RequestMapping.ToEnum<VerificationStatus>(request.Status, "verification status");
        var check = await steps.OpenAsync(request.Step, credential.ToRef(), cancellationToken);

        credential.RecordDirectoryVerification(
            status, request.Message, request.RosterSize, clock.GetUtcNow(), check?.AskedUpTo, check?.Execution.Id);
        check?.Complete(new ReadDirectoryReport(status, request.Message), principal.PrincipalId);

        repository.Update(credential);
        return credential.Id;
    }
}

/// <summary>
/// The credential's access for each place where one purpose uses it, with the address to present it at. It is issued
/// only for the check.
/// </summary>
/// <remarks>
/// This is the second way a secret leaves the Orchestrator, and it is narrower than it looks. The address is chosen
/// here, under the credential's own prefixes, so the caller cannot direct the secret anywhere else. It is audited like
/// a fetch. The host may refuse to issue anything, for example when a GitHub App is not installed for that owner. That
/// refusal is the check's answer. It is returned rather than thrown, so it is recorded like any other answer.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Checks.Material)]
public sealed record IssueCredentialForCheckCommand(Guid Id, [property: AcceptedValues(typeof(CredentialPurpose))] string Purpose, string? Reason = null)
    : ICommand<IssueCredentialForCheckCommand, IReadOnlyList<CredentialCheckRequest>?>;

internal sealed class IssueCredentialForCheckCommandHandler(
    ICredentialRepository repository,
    IBlueprintReader blueprints,
    ICredentialBroker broker,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal)
    : IRequestHandler<IssueCredentialForCheckCommand, ValueTask<IReadOnlyList<CredentialCheckRequest>?>>
{
    // Enough to find one source this credential is the one used for, without reading every version on a host.
    private const int Candidates = 50;

    public async ValueTask<IReadOnlyList<CredentialCheckRequest>?> Handle(
        IssueCredentialForCheckCommand request,
        CancellationToken cancellationToken)
    {
        var purpose = RequestMapping.ToEnum<CredentialPurpose>(request.Purpose, "purpose");

        if (await repository.GetAsync(request.Id, cancellationToken) is not { } credential)
            return null;

        var checks = new List<CredentialCheckRequest>();

        if (purpose == CredentialPurpose.SourceAccess)
        {
            foreach (var access in credential.SourceAccess)
                checks.Add(await CheckSourceAsync(credential, access, request.Reason, cancellationToken));
        }

        // The directory is read where it is configured, so the check is told only that this credential reads it: the
        // reader asks the broker for its own token, as a sync does, and that issue is the one audited (ADR010).
        if (purpose == CredentialPurpose.Directory && credential.Directory is not null)
        {
            checks.Add(new DirectoryCheck(purpose.ToString(), "the directory"));
        }

        return checks;
    }

    private async Task<CredentialCheckRequest> CheckSourceAsync(
        Credential credential,
        CredentialSourceAccess access,
        string? reason,
        CancellationToken ct)
    {
        var versions = new List<BlueprintVersion>();
        foreach (var host in access.Hosts)
            versions.AddRange(await blueprints.GetVersionsFetchedFromHostAsync(access.SourceType, host, Candidates, ct));

        var credentials = await repository.GetOpeningAsync(access.SourceType, ct);

        var (address, namedByBlueprint) = credential.AddressToCheck(
            access.SourceType,
            versions.OrderByDescending(version => version.CreatedAt).SelectMany(version => new[] { version.Tool.Source, version.ToolAt(EnvironmentLevel.Slot)?.Source }).OfType<BlueprintArtifactSource>(),
            credentials);

        CredentialHandlers.AuditIssue(
            auditLog, principal.PrincipalId, credential, CredentialPurpose.SourceAccess, address, reason);

        var purpose = CredentialPurpose.SourceAccess.ToString();
        var sourceType = access.SourceType.ToString();

        try
        {
            var issued = await broker.IssueForSourceAsync(credential, access.SourceType, address, ct);
            return new IssuedSourceCheck(purpose, address, sourceType, access.UrlPrefixes, namedByBlueprint, issued);
        }
        catch (CredentialRefusedException refused)
        {
            return new RefusedSourceCheck(
                purpose, address, sourceType, access.UrlPrefixes, namedByBlueprint, refused.Status.ToString(), refused.Message);
        }
    }
}

// ── Its own check ──

/// <summary>
/// What a credential's own check presents, and to whom: the issuer its identity names (ADR018).
/// </summary>
/// <remarks>
/// This is the third way a secret leaves the Orchestrator, and it is as narrow as the others. The secret is presented
/// only to the credential's own issuer, never where the caller chooses, and the issue is audited on the credential. The
/// Orchestrator holds the keys of a GitHub App and an Entra app, so it asks their issuers here, and the answer comes
/// back instead of a secret. A role is assumed here first, so a trust policy that no longer lets the platform in is
/// also an answer.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Checks.Material)]
public sealed record IssueCredentialForIdentityCheckCommand(Guid Id, string? Reason = null)
    : ICommand<IssueCredentialForIdentityCheckCommand, CredentialIdentityProbe?>;

internal sealed class IssueCredentialForIdentityCheckCommandHandler(
    ICredentialRepository repository,
    ICredentialBroker broker,
    IExecutionTargetSessionBroker sessions,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal)
    : IRequestHandler<IssueCredentialForIdentityCheckCommand, ValueTask<CredentialIdentityProbe?>>
{
    // Long enough to ask who it is, and nothing more.
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public async ValueTask<CredentialIdentityProbe?> Handle(
        IssueCredentialForIdentityCheckCommand request,
        CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(request.Id, cancellationToken) is not { } credential)
            return null;

        CredentialIdentityProbe probe;

        try
        {
            probe = credential.Identity.IsCheckedByTheOrchestrator
                ? await broker.IssueForIdentityCheckAsync(credential, cancellationToken)
                : CredentialIdentityProbe.Presenting(
                    credential, session: await sessions.IssueForCredentialAsync(credential, Lifetime, cancellationToken));
        }
        catch (CredentialRefusedException refused)
        {
            probe = CredentialIdentityProbe.Answered(credential, refused.Status, refused.Message);
        }
        catch (OrchestratorDomainException refused)
        {
            probe = CredentialIdentityProbe.Answered(credential, VerificationStatus.Misconfigured, refused.Message);
        }

        // Only when something left: an answer the Orchestrator found itself handed nobody a secret.
        if (probe is not AnsweredIdentityProbe)
        {
            auditLog.Add(new AuditLog(
                credential.Id,
                InfrastructureEntityTypes.Credential,
                "credential-issued",
                principal.PrincipalId,
                correlationId: null,
                payload: JsonSerializer.Serialize(new
                {
                    credential = credential.Name.ToString(),
                    purpose = CredentialVerificationChangedDomainEvent.OwnCheck,
                    issuer = credential.Identity.Issuer,
                    reason = request.Reason
                }),
                description: EventWording.Because($"Issued for its own check at {credential.Identity.Issuer}", request.Reason),
                entityName: credential.Name.ToString()));
        }

        return probe;
    }
}

/// <summary>
/// Records what asking a credential's issuer found. It is an observation, so it is accepted whoever owns the
/// credential.
/// </summary>
/// <param name="AuthenticatedAs">Who the issuer said the credential is, when it accepted it.</param>
/// <param name="ExpiresAt">When the issuer stops accepting the credential, if the issuer said.</param>
/// <param name="Step">The check step this answers.</param>
[RequiresPermission(InternalPermissionNames.Checks.Record)]
public sealed record RecordCredentialIdentityCheckCommand(
    Guid Id,
    [property: AcceptedValues(typeof(VerificationStatus))] string Status,
    string? Message = null,
    string? AuthenticatedAs = null,
    WorkflowStepRef? Step = null,
    DateTimeOffset? ExpiresAt = null) : ICommand<RecordCredentialIdentityCheckCommand>;

internal sealed class RecordCredentialIdentityCheckCommandHandler(
    ICredentialRepository repository,
    CheckStepResolver steps,
    ICurrentPrincipal principal,
    TimeProvider clock)
    : IRequestHandler<RecordCredentialIdentityCheckCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordCredentialIdentityCheckCommand request, CancellationToken cancellationToken)
    {
        var credential = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(CredentialHandlers.EntityType, request.Id);

        var status = RequestMapping.ToEnum<VerificationStatus>(request.Status, "verification status");
        var check = await steps.OpenAsync(request.Step, credential.ToRef(), cancellationToken);

        credential.RecordIdentityVerification(
            status, request.Message, request.AuthenticatedAs, clock.GetUtcNow(), check?.AskedUpTo, check?.Execution.Id,
            request.ExpiresAt);
        check?.Complete(new VerifyIdentityReport(status, request.Message, request.AuthenticatedAs), principal.PrincipalId);

        repository.Update(credential);
        return credential.Id;
    }
}
