using GreenDonut.Data;
using Lembos.Core;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Infrastructure;

internal sealed class CredentialReadStore(OrchestratorDbContext context) : ICredentialReadStore
{
    public async Task<CredentialModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(credential => credential.Id == id, ct));

    public async Task<IReadOnlyDictionary<Guid, CredentialModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default) =>
        (await Detailed().Where(credential => ids.Contains(credential.Id)).ToListAsync(ct))
            .ToDictionary(credential => credential.Id, credential => Map(credential)!);

    /// <remarks>
    /// Filtered and paged in memory, because SQL cannot search inside the converted prefixes column. There is one row
    /// per account somebody holds, so the set is small.
    /// </remarks>
    public async Task<PagedResult<CredentialModel>> ListAsync(
        ListCredentialsQuery query,
        IReadOnlyCollection<Guid>? owners = null,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var matching = (await MatchingAsync(query, owners, ct)).OrderBy(KeyOf, Order).ToList();

        return new PagedResult<CredentialModel>(
            [.. matching.Skip(skip).Take(pageSize).Select(credential => Map(credential)!)],
            page,
            pageSize,
            matching.Count);
    }

    public async Task<Page<CredentialModel>> ListPageAsync(
        ListCredentialsQuery filter,
        IReadOnlyCollection<Guid>? owners,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        // Paged in memory, as the offset list is: what a credential allows and what it opens are its own rules.
        var page = (await MatchingAsync(filter, owners, ct)).ToKeysetPage(KeyOf, Order, paging);
        return page.MapItems(paging, Map);
    }

    private sealed record NameKey(string Namespace, string Name, Guid Id);

    private static NameKey KeyOf(Credential credential) =>
        new(credential.Name.Namespace, credential.Name.Name, credential.Id);

    /// <summary>By namespace and then name, compared by character code, as the offset list orders.</summary>
    private static readonly IComparer<NameKey> Order = Comparer<NameKey>.Create((left, right) =>
        string.CompareOrdinal(left.Namespace, right.Namespace) is var byNamespace and not 0 ? byNamespace
        : string.CompareOrdinal(left.Name, right.Name) is var byName and not 0 ? byName
        : left.Id.CompareTo(right.Id));

    private async Task<List<Credential>> MatchingAsync(
        ListCredentialsQuery query,
        IReadOnlyCollection<Guid>? owners,
        CancellationToken ct)
    {
        var source = Detailed();

        if (Enum.TryParse<CredentialType>(query.Type, ignoreCase: true, out var type))
            source = source.Where(credential => credential.Type == type);

        if (owners is not null)
            source = source.Where(credential => owners.Contains(credential.OwnerId));

        var provider = Enum.TryParse<CredentialProvider>(query.Provider, ignoreCase: true, out var parsedProvider)
            ? parsedProvider
            : (CredentialProvider?)null;

        var rows = await source.ToListAsync(ct);
        var term = query.Search?.Trim();
        var purpose = Enum.TryParse<CredentialPurpose>(query.Purpose, ignoreCase: true, out var parsed)
            ? parsed
            : (CredentialPurpose?)null;

        var matching = rows
            .Where(credential => purpose is not { } wanted || credential.Allows(wanted))
            .Where(credential => provider is not { } grouped || credential.Provider == grouped)
            .Where(credential => string.IsNullOrEmpty(term)
                || credential.Name.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)
                || credential.SourceAccess.Any(access => access.UrlPrefixes.Any(prefix =>
                    prefix.Contains(term, StringComparison.OrdinalIgnoreCase))))
            .ToList();

        return matching;
    }

    private IQueryable<Credential> Detailed() =>
        context.Credentials.AsNoTracking()
            .Include(credential => credential.SourceAccess)
            .Include(credential => credential.Directory)
            .Include(credential => credential.CreatedBy)
            .Include(credential => credential.LastModifiedBy);

    // The secret is never mapped. When it was written is the only thing about it a reader sees.
    private static CredentialModel? Map(Credential? credential)
    {
        if (credential is null)
            return null;

        var basics = new CredentialBasics(
            credential.Id,
            credential.Name.Namespace,
            credential.Name.Name,
            credential.Name.ToString(),
            credential.Type.ToString(),
            credential.Provider.ToString(),
            credential.Identity.Issuer,
            Map(credential.Origin),
            credential.Description,
            credential.OwnerId,
            ReadStoreMapping.ToAudit(credential),
            [.. credential.Purposes.Select(purpose => purpose.ToString())],
            [
                .. credential.SourceAccess
                    .OrderBy(access => access.SourceType)
                    .Select(access => new CredentialSourceAccessModel(
                        access.SourceType.ToString(),
                        [.. access.UrlPrefixes],
                        access.VerificationStatus,
                        access.VerifiedAt,
                        access.VerificationMessage,
                        access.CheckRequestedAt))
            ],
            credential.Directory is { } directory
                ? new CredentialDirectoryUseModel(
                    directory.VerificationStatus,
                    directory.VerifiedAt,
                    directory.VerificationMessage,
                    directory.LastReadAt,
                    directory.RosterSize,
                    directory.CheckRequestedAt)
                : null,
            new CredentialIdentityCheckModel(
                credential.IdentityCheck.VerificationStatus,
                credential.IdentityCheck.VerifiedAt,
                credential.IdentityCheck.VerificationMessage,
                credential.IdentityCheck.AuthenticatedAs,
                credential.IdentityCheck.CheckRequestedAt,
                credential.IdentityCheck.ExpiresAt),
            credential.CanBeChecked);

        return credential switch
        {
            HttpsTokenCredential { Identity: var https } => new HttpsTokenCredentialModel(basics, https.Username, https.Url),
            SshKeyCredential { Identity: var ssh } => new SshKeyCredentialModel(
                basics, ssh.User, ssh.Host, ssh.HostKeyFingerprint),
            GitHubAppCredential { Identity: var app } => new GitHubAppCredentialModel(basics, app.AppId, app.ApiUrl),
            GitLabTokenCredential { Identity: var gitlab } => new GitLabTokenCredentialModel(basics, gitlab.Url),
            OktaTokenCredential { Identity: var okta } => new OktaTokenCredentialModel(basics, okta.Url),
            EntraAppCredential { Identity: var entra } => new EntraAppCredentialModel(
                basics, entra.TenantId, entra.ClientId),
            AwsAccessKeyCredential { Identity: var key } => new AwsAccessKeyCredentialModel(
                basics, key.AccessKeyId, key.Partition, key.EmulatorUrl),
            AwsRoleCredential { Identity: var role } => new AwsRoleCredentialModel(
                basics, role.RoleArn, role.ExternalId, role.Partition, role.EmulatorUrl),
            AwsAmbientCredential { Identity: var ambient } => new AwsAmbientCredentialModel(
                basics, ambient.Partition, ambient.EmulatorUrl),
            KubeConfigCredential => new KubeConfigCredentialModel(basics),
            KubeTokenCredential { Identity: var token } => new KubeTokenCredentialModel(
                basics, token.ServerUrl, token.CertificateAuthority),
            KubeClientCertificateCredential { Identity: var certificate } => new KubeClientCertificateCredentialModel(
                basics, certificate.Certificate, certificate.ServerUrl, certificate.CertificateAuthority),
            CloudflareApiTokenCredential { Identity: var cloudflare } => new CloudflareApiTokenCredentialModel(
                basics, cloudflare.AccountId),
            AzureServicePrincipalCredential { Identity: var principal } => new AzureServicePrincipalCredentialModel(
                basics, principal.TenantId, principal.ClientId, principal.EmulatorUrl),
            AzureAmbientCredential { Identity: var ambient } => new AzureAmbientCredentialModel(
                basics, ambient.ClientId, ambient.TenantId),
            GcpServiceAccountKeyCredential { Identity: var key } => new GcpServiceAccountKeyCredentialModel(
                basics, key.ServiceAccount, key.UniverseDomain, key.EmulatorUrl),
            GcpImpersonationCredential { Identity: var impersonation } => new GcpImpersonationCredentialModel(
                basics, impersonation.ServiceAccount, impersonation.UniverseDomain, impersonation.EmulatorUrl),
            GcpAmbientCredential { Identity: var ambient } => new GcpAmbientCredentialModel(basics, ambient.UniverseDomain),
            SlackAppCredential => new SlackAppCredentialModel(basics),
            TeamsBotCredential { Identity: var bot } => new TeamsBotCredentialModel(basics, bot.AppId, bot.TenantId),
            SmtpRelayCredential { Identity: var relay } => new SmtpRelayCredentialModel(
                basics, relay.Url, relay.Security, relay.Username),
            SigningKeyCredential => new SigningKeyCredentialModel(basics),
            _ => throw new InvalidOperationException($"No read model for {Article.Before(credential.GetType().Name)}.")
        };
    }

    private static CredentialOriginModel Map(CredentialOrigin origin) => origin switch
    {
        PortalOrigin portal => new PortalOriginModel(portal.RotatedAt),
        InstallationOrigin => new InstallationOriginModel(),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(origin.GetType().Name)}.")
    };
}
