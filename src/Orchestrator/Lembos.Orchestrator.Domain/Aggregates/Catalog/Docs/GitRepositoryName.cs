namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

/// <summary>
/// Which repository a Git address names, however the address is written: <c>https://github.com/acme/payments</c>,
/// <c>https://github.com/acme/payments.git</c> and <c>git@github.com:acme/payments.git</c> are one.
/// </summary>
/// <param name="Host">In lower case, without a user name or a port.</param>
/// <param name="Path">The owner and the name, with no slash at either end and no <c>.git</c>.</param>
public sealed record GitRepositoryName(string Host, string Path)
{
    /// <summary>The repository <paramref name="address"/> names; null when it is no Git address.</summary>
    public static GitRepositoryName? Of(string address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (Parts(address.Trim()) is not var (host, path))
            return null;

        path = path.Trim('/');

        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            path = path[..^4];

        return host.Length == 0 || path.Length == 0 ? null : new GitRepositoryName(host.ToLowerInvariant(), path);
    }

    private static (string Host, string Path)? Parts(string address)
    {
        if (address.Contains("://", StringComparison.Ordinal))
        {
            return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "ssh"
                ? (uri.Host, uri.AbsolutePath)
                : null;
        }

        // Git's short SSH form, user@host:path.
        var at = address.IndexOf('@');
        var colon = address.IndexOf(':', at + 1);

        return at < 0 || colon < 0 ? null : (address[(at + 1)..colon], address[(colon + 1)..]);
    }

    // The hosts Lembos meets take an owner and a name in any case.
    public bool Equals(GitRepositoryName? other) =>
        other is not null
        && Host.Equals(other.Host, StringComparison.OrdinalIgnoreCase)
        && Path.Equals(other.Path, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() => HashCode.Combine(
        StringComparer.OrdinalIgnoreCase.GetHashCode(Host),
        StringComparer.OrdinalIgnoreCase.GetHashCode(Path));
}
