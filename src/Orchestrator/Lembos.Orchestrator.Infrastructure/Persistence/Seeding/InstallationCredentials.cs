using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories;
using Lembos.Orchestrator.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>
/// Brings the credentials the installation declares into line with its configuration: declares what is new, applies
/// what changed, and removes what it no longer declares (ADR018).
/// </summary>
/// <remarks>
/// Runs on every start, as the built-in roles do, because a declared credential refuses every command. The rows hold no
/// secret: the configuration does, and the broker reads it from there.
/// <para>
/// A change that the execution targets naming a credential could not follow fails the start, as the Portal refuses the
/// same change (ADR011). Examples are another type, an owner that does not reach them, or no declaration at all. The
/// targets are given another credential first, and the deployment comes after.
/// </para>
/// </remarks>
internal static class InstallationCredentials
{
    public static async Task ReconcileAsync(
        OrchestratorDbContext context,
        CredentialsConfig config,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var existing = await context.Credentials
            .Include(credential => credential.SourceAccess)
            .Include(credential => credential.Directory)
            .Where(credential => credential.IsDeclared)
            .ToDictionaryAsync(credential => credential.Id, cancellationToken);

        EnsureNoPrefixIsDeclaredTwice(config);

        var declared = new HashSet<Guid>();

        foreach (var (name, entry) in config.Installation.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var key = $"{CredentialsConfig.SectionName}:Installation:{name}";
            var id = Credential.DeclaredId(name);
            declared.Add(id);

            try
            {
                var type = Enum.TryParse<CredentialType>(entry.Type, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                    ? parsed
                    : throw new OrchestratorDomainException(
                        $"'{entry.Type}' is not a credential type: {string.Join(", ", Enum.GetNames<CredentialType>())}.");
                var identity = CredentialIdentity.For(
                    type, entry.Username, entry.AppId, entry.ApiUrl, entry.HostKeyFingerprint, entry.TenantId, entry.RoleArn,
                    entry.ExternalId, entry.ClientCertificate, entry.Url, entry.Host, entry.EmulatorUrl, entry.ServerUrl,
                    entry.CertificateAuthority, entry.Security, entry.Cloud, accountId: entry.AccountId,
                    serviceAccount: entry.ServiceAccount);
                var ownerId = await OwnerOfAsync(context, entry.Owner, cancellationToken);
                var qualified = QualifiedName.In(
                    string.IsNullOrWhiteSpace(entry.Namespace) ? Credential.DefaultDeclaredNamespace : entry.Namespace, name);
                await EnsureNameIsFreeAsync(context, id, qualified, cancellationToken);

                if (existing.TryGetValue(id, out var credential) && credential.Type != type)
                {
                    // A credential is one type for its life, so a declaration of another type replaces it: the same key
                    // declared anew, under the same id — which keeps the targets naming it pointed at it.
                    credential.Undeclare(PlatformPrincipal.Id);
                    context.Credentials.Remove(credential);
                    logger.LogInformation("Replaced the installation credential {Name}: it is declared as a {Type} now.",
                        credential.Name, type);
                    credential = null;
                }

                if (credential is null)
                {
                    credential = Credential.Declare(name, qualified, identity, ownerId, entry.Description, PlatformPrincipal.Id);
                    context.Credentials.Add(credential);
                    logger.LogInformation("Declared the installation credential {Name}.", credential.Name);
                }

                var sourceAccess = SourceAccessOf(entry, type);

                // Reconciled before it takes anything, so what yields names it as it is now called.
                credential.Reconcile(
                    qualified, identity, ownerId, entry.Description, sourceAccess, entry.Directory, entry.Notifications,
                    entry.Mail, PlatformPrincipal.Id);
                await TakePrefixesAsync(context, credential, sourceAccess, logger, cancellationToken);
                await CheckTargetsAsync(context, credential, cancellationToken);
            }
            catch (OrchestratorDomainException refused)
            {
                // A startup failure rather than a credential left half-applied: the configuration is the credential, so
                // one it cannot be is a deployment to correct, and saying so here names the key that has to change.
                throw new InvalidOperationException($"{key} cannot be applied: {refused.Message}", refused);
            }
        }

        foreach (var credential in existing.Values.Where(credential => !declared.Contains(credential.Id)))
        {
            if (await TargetsNamingAsync(context, credential.Id, cancellationToken) is { Count: > 0 } naming)
            {
                throw new InvalidOperationException(
                    $"{CredentialsConfig.SectionName}:Installation:{credential.Name.Name} is no longer declared, and "
                    + $"{string.Join(", ", naming.Select(target => $"'{target.Name}'"))} authenticate with it. Give them "
                    + "another credential first.");
            }

            credential.Undeclare(PlatformPrincipal.Id);
            context.Credentials.Remove(credential);
            logger.LogInformation("Removed the installation credential {Name}: its configuration no longer declares it.",
                credential.Name);
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Refuses a prefix that two declared credentials both open. No start could resolve this contradiction in the
    /// configuration, so it is found before anything is applied.
    /// </summary>
    private static void EnsureNoPrefixIsDeclaredTwice(CredentialsConfig config)
    {
        var claimed = new Dictionary<(string SourceType, string Prefix), string>();

        foreach (var (name, entry) in config.Installation)
        {
            var type = Enum.TryParse<CredentialType>(entry.Type, ignoreCase: true, out var parsed) ? parsed : CredentialType.HttpsToken;

            foreach (var (sourceTypeName, prefixes) in entry.SourceAccess)
            {
                var sourceType = Enum.Parse<BlueprintArtifactSourceType>(sourceTypeName, ignoreCase: true);

                foreach (var prefix in prefixes.Where(prefix => !string.IsNullOrWhiteSpace(prefix)))
                {
                    var normalized = CredentialSourceAccess.NormalizePrefix(sourceType, type, prefix).ToLowerInvariant();

                    if (claimed.TryGetValue((sourceTypeName, normalized), out var other) && other != name)
                    {
                        throw new InvalidOperationException(
                            $"{CredentialsConfig.SectionName}:Installation:{name} and :{other} both open {prefix}. A prefix "
                            + "is opened by one credential.");
                    }

                    claimed[(sourceTypeName, normalized)] = name;
                }
            }
        }
    }

    /// <summary>
    /// Refuses a name another credential already has. Unlike a prefix, a name cannot be taken from a Portal credential
    /// without renaming it under its owner. So the start names that credential, and the declaration or that credential
    /// changes.
    /// </summary>
    private static async Task EnsureNameIsFreeAsync(OrchestratorDbContext context, Guid id, QualifiedName name, CancellationToken ct)
    {
        if (await context.Credentials.AnyAsync(
                credential => credential.Id != id
                    && credential.Name.Namespace == name.Namespace
                    && credential.Name.Name == name.Name,
                ct))
        {
            throw new OrchestratorDomainException(
                $"A credential is already named {name}. Rename it in the Portal, or give this declaration another namespace.");
        }
    }

    /// <summary>
    /// Asks for a check of every target in service that names the credential. Its secret is in the configuration, so a
    /// rotation there is noticed only by presenting it. Refuses a declaration those targets could no longer sign in
    /// with.
    /// </summary>
    private static async Task CheckTargetsAsync(OrchestratorDbContext context, Credential credential, CancellationToken ct)
    {
        foreach (var target in await TargetsNamingAsync(context, credential.Id, ct))
        {
            if (credential.TargetMethod != target.Method)
            {
                throw new OrchestratorDomainException(
                    $"'{target.Name}' authenticates with it by {target.Method}, which {Article.Before(credential.Type)} "
                    + "credential is not. Give the target another credential first.");
            }

            if (credential.Identity.CloudName != target.Registered!.CredentialCloud)
            {
                throw new OrchestratorDomainException(
                    $"'{target.Name}' is in {target.Connection.CloudName}, and the declaration now issues it in "
                    + $"{credential.Identity.CloudName}. Give the target another credential first.");
            }

            var chain = await AncestorWalk.ClimbAsync(
                id => context.Groups.AsNoTracking()
                    .Where(group => group.Id == id)
                    .Select(group => new AncestorWalk.Node(group.Id, group.ParentGroupId)),
                target.OwnerId, ct);

            if (!chain.Contains(credential.OwnerId))
            {
                throw new OrchestratorDomainException(
                    $"'{target.Name}' authenticates with it, and its owner does not reach that target. Give the target "
                    + "another credential first, or declare an owner above it.");
            }

            target.RequestCheck(PlatformPrincipal.Id);
        }
    }

    private static async Task<List<ExecutionTarget>> TargetsNamingAsync(
        OrchestratorDbContext context, Guid credentialId, CancellationToken ct) =>
        await context.ExecutionTargets
            .Where(target => target.Registered!.CredentialId == credentialId
                             && target.Status != ExecutionTargetStatus.Decommissioned)
            .ToListAsync(ct);

    /// <summary>The group named, or the built-in Platform group when none is.</summary>
    private static async Task<Guid> OwnerOfAsync(OrchestratorDbContext context, string? owner, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(owner))
            return BuiltInGroups.PlatformGroupId;

        return await context.Groups
                   .Where(group => group.Name == owner)
                   .Select(group => (Guid?)group.Id)
                   .FirstOrDefaultAsync(ct)
               ?? throw new OrchestratorDomainException($"The owner '{owner}' names no group.");
    }

    private static Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>> SourceAccessOf(
        InstallationCredentialConfig entry,
        CredentialType type)
    {
        var sourceAccess = new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>();

        foreach (var (sourceTypeName, prefixes) in entry.SourceAccess)
        {
            var sourceType = Enum.Parse<BlueprintArtifactSourceType>(sourceTypeName, ignoreCase: true);
            sourceAccess[sourceType] = CredentialSourceAccess.NormalizePrefixes(sourceType, type, prefixes);
        }

        return sourceAccess;
    }

    /// <summary>
    /// Takes each prefix it declares from a credential registered in the Portal that already opens it.
    /// </summary>
    /// <remarks>
    /// The declaration wins, because otherwise it would open nothing, with nothing on its page to say why. The Portal
    /// refuses a new clash with a declared prefix, so this only resolves one that existed before the declaration. The
    /// credential that gives up the prefix records where it went.
    /// </remarks>
    private static async Task TakePrefixesAsync(
        OrchestratorDbContext context,
        Credential declared,
        IReadOnlyDictionary<BlueprintArtifactSourceType, IReadOnlyList<string>> sourceAccess,
        ILogger logger,
        CancellationToken ct)
    {
        foreach (var (sourceType, wanted) in sourceAccess)
        {
            var holders = await context.Credentials
                .Include(credential => credential.SourceAccess)
                .Include(credential => credential.Name)
                .Where(credential => !credential.IsDeclared
                                     && credential.SourceAccess.Any(access => access.SourceType == sourceType))
                .ToListAsync(ct);

            foreach (var holder in holders)
            {
                var taken = holder.SourceAccessFor(sourceType)!.UrlPrefixes
                    .Where(prefix => wanted.Contains(prefix, StringComparer.OrdinalIgnoreCase))
                    .ToList();

                if (taken.Count == 0)
                    continue;

                holder.YieldTo(declared, sourceType, taken, PlatformPrincipal.Id);
                logger.LogWarning(
                    "The installation credential {Name} declares {Prefixes}, which {Holder} opened; {Holder} no longer does.",
                    declared.Name, string.Join(", ", taken), holder.Name, holder.Name);
            }
        }
    }
}
