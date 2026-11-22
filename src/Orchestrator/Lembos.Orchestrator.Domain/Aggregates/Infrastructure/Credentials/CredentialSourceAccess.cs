using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>One type of source a credential opens, under its URL prefixes (ADR018).</summary>
public class CredentialSourceAccess : Entity
{
    private readonly List<string> _urlPrefixes = [];

    public BlueprintArtifactSourceType SourceType { get; private set; }

    /// <summary>
    /// Stored as normalised by <see cref="SourceAddress.Normalize"/>, each written for the credential's transport.
    /// </summary>
    public IReadOnlyList<string> UrlPrefixes => _urlPrefixes.AsReadOnly();

    // ── Verification: an observation, writable forever ──

    /// <summary>Whether the host accepted the credential for these sources the last time it was presented.</summary>
    public VerificationStatus VerificationStatus { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public string? VerificationMessage { get; private set; }

    public DateTimeOffset? CheckRequestedAt { get; private set; }

    public bool IsCheckPending => CheckRequestedAt is not null;

    /// <summary>The hosts the prefixes name, which candidate sources are narrowed by.</summary>
    public IReadOnlyList<string> Hosts =>
        [.. _urlPrefixes.Select(SourceAddress.HostOf).Distinct(StringComparer.OrdinalIgnoreCase)];

    // EF Core
    protected CredentialSourceAccess() { }

    internal CredentialSourceAccess(BlueprintArtifactSourceType sourceType, IEnumerable<string> urlPrefixes)
    {
        Id = Guid.CreateVersion7();
        SourceType = sourceType;
        _urlPrefixes.AddRange(urlPrefixes);
        VerificationStatus = VerificationStatus.Unknown;
    }

    /// <summary>The length of the longest prefix covering <paramref name="source"/>, or null when none does.</summary>
    public int? MatchLength(BlueprintArtifactSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.Type != SourceType)
            return null;

        var address = SourceAddress.Normalize(source.Address);

        return _urlPrefixes
            .Where(prefix => SourceAddress.Covers(prefix, address))
            .Select(prefix => (int?)prefix.Length)
            .Max();
    }

    // ── Changed through the credential ──

    /// <returns>Whether anything changed.</returns>
    internal bool ReplacePrefixes(IReadOnlyList<string> urlPrefixes)
    {
        if (urlPrefixes.SequenceEqual(_urlPrefixes, StringComparer.OrdinalIgnoreCase))
            return false;

        _urlPrefixes.Clear();
        _urlPrefixes.AddRange(urlPrefixes);
        return true;
    }

    /// <summary>A stale accepted is worse than Unknown: it is the answer somebody would rely on.</summary>
    internal void Invalidate()
    {
        VerificationStatus = VerificationStatus.Unknown;
        VerificationMessage = null;
        VerifiedAt = null;
    }

    internal void AskForCheck(DateTimeOffset at) => CheckRequestedAt = at;

    /// <summary>Closes the ask a check made at <paramref name="upTo"/> was for, answered or not (ADR018).</summary>
    /// <returns>Whether an ask was open and is now closed.</returns>
    internal bool CloseCheckRequest(DateTimeOffset upTo) => CheckAsks.Close(CheckRequestedAt, upTo, open => CheckRequestedAt = open);

    /// <returns>Whether the answer changed — the only time it is announced.</returns>
    internal bool RecordVerification(VerificationStatus status, string? message, DateTimeOffset checkedAt, DateTimeOffset? askedUpTo)
    {
        var changed = VerificationStatus != status;

        VerificationStatus = status;
        VerificationMessage = message;
        VerifiedAt = checkedAt;
        CheckRequestedAt = CheckAsks.Answered(CheckRequestedAt, askedUpTo);

        return changed;
    }

    // ── Prefixes ──

    /// <summary>The prefixes, normalised, each written for the credential's transport, none covering another.</summary>
    /// <remarks>
    /// A prefix that another prefix of the same credential covers would never decide which credential is used, and
    /// listing it suggests a distinction that does not exist.
    /// </remarks>
    public static List<string> NormalizePrefixes(
        BlueprintArtifactSourceType sourceType,
        CredentialType credentialType,
        IEnumerable<string> urlPrefixes)
    {
        ArgumentNullException.ThrowIfNull(urlPrefixes);

        var prefixes = urlPrefixes
            .Where(prefix => !string.IsNullOrWhiteSpace(prefix))
            .Select(prefix => NormalizePrefix(sourceType, credentialType, prefix))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(prefix => prefix, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (prefixes.FirstOrDefault(prefix => prefixes.Any(other => other != prefix && SourceAddress.Covers(other, prefix)))
            is { } covered)
        {
            throw new OrchestratorDomainException(
                $"'{covered}' is already covered by another prefix of this credential. Give it a credential of its own "
                + "if it needs a different one.");
        }

        return prefixes;
    }

    /// <summary>One prefix, normalised and checked against the transport the credential presents over.</summary>
    /// <remarks>A prefix in the wrong form would cover nothing the credential could be presented to.</remarks>
    public static string NormalizePrefix(
        BlueprintArtifactSourceType sourceType,
        CredentialType credentialType,
        string urlPrefix)
    {
        if (string.IsNullOrWhiteSpace(urlPrefix))
            throw new OrchestratorDomainException("A URL prefix cannot be empty.");

        var prefix = SourceAddress.Normalize(urlPrefix);

        if (sourceType == BlueprintArtifactSourceType.Oci)
        {
            if (prefix.Contains("://", StringComparison.Ordinal))
            {
                throw new OrchestratorDomainException(
                    $"'{urlPrefix}' has a scheme. A credential opens a registry by host and path, as an image "
                    + "reference writes them — e.g. ghcr.io/acme.");
            }

            return prefix;
        }

        var transport = SourceAddress.TransportOf(prefix);

        if (credentialType == CredentialType.SshKey && transport != SourceTransport.Ssh)
        {
            throw new OrchestratorDomainException(
                $"'{urlPrefix}' is not an SSH address. An SSH key opens repositories addressed over SSH — e.g. "
                + "git@github.com:acme or ssh://git@github.com/acme.");
        }

        if (credentialType != CredentialType.SshKey && transport != SourceTransport.Https)
        {
            throw new OrchestratorDomainException(
                $"'{urlPrefix}' is not an http or https URL. This credential is presented over HTTPS, so it opens "
                + "repositories addressed that way — e.g. https://github.com/acme.");
        }

        return prefix;
    }
}
