using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>How a git address is reached.</summary>
public enum SourceTransport
{
    /// <summary>No scheme — an OCI image reference.</summary>
    None = 0,
    Https = 1,
    Ssh = 2
}

/// <summary>
/// The one way an artifact address is written for comparing, by a credential's prefix and by whatever fetches it.
/// </summary>
/// <remarks>Git writes one SSH address two ways, and a prefix in one form would miss a source in the other.</remarks>
public static class SourceAddress
{
    public static string Normalize(string address)
    {
        ArgumentNullException.ThrowIfNull(address);

        var value = address.Trim().TrimEnd('/');

        if (IsScpLike(value))
        {
            var colon = value.IndexOf(':', StringComparison.Ordinal);
            value = $"ssh://{value[..colon]}/{value[(colon + 1)..].TrimStart('/')}";
        }

        return value.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;
    }

    /// <summary>
    /// Whether <paramref name="prefix"/> covers <paramref name="address"/>, at a path boundary. Both are normalised.
    /// </summary>
    /// <remarks>
    /// The boundary is what matters. A bare string prefix would send the token for <c>https://github.com/acme</c> to
    /// <c>https://github.com/acme-evil/trap</c>, handing a credential to whoever registers the most similar name.
    /// </remarks>
    public static bool Covers(string prefix, string address)
    {
        if (!address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        return address.Length == prefix.Length
            || prefix[^1] is '/' or ':'
            || address[prefix.Length] is '/' or ':';
    }

    public static SourceTransport TransportOf(string normalized) =>
        normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? SourceTransport.Https
            : normalized.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)
                ? SourceTransport.Ssh
                : SourceTransport.None;

    /// <summary>The host an address names, without a user or port.</summary>
    public static string HostOf(string normalized)
    {
        if (TransportOf(normalized) == SourceTransport.None)
            return normalized.Split('/', 2)[0];

        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            ? uri.Host
            : throw new OrchestratorDomainException($"'{normalized}' is not an address with a host.");
    }

    /// <summary>
    /// The owner and repository a hosted git address names — <c>acme</c> and <c>infra</c> in
    /// <c>https://github.com/acme/infra</c> — or the owner alone for an organisation's address.
    /// </summary>
    public static (string Owner, string? Repository) OwnerAndRepository(string normalized)
    {
        var path = Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            ? uri.AbsolutePath
            : normalized;

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        return segments.Length switch
        {
            0 => throw new OrchestratorDomainException($"'{normalized}' names no owner."),
            1 => (segments[0], null),
            _ => (segments[0], segments[1])
        };
    }

    /// <summary><c>user@host:path</c>, git's short SSH form — a colon before any slash, and no scheme.</summary>
    private static bool IsScpLike(string value)
    {
        if (value.Contains("://", StringComparison.Ordinal))
            return false;

        var colon = value.IndexOf(':', StringComparison.Ordinal);
        var slash = value.IndexOf('/', StringComparison.Ordinal);

        return colon > 0 && (slash < 0 || colon < slash) && value.Contains('@', StringComparison.Ordinal);
    }
}
