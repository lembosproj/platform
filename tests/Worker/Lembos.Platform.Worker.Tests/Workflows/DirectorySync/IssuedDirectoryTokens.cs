using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>The broker, as a directory source sees it: a token per read, named after what it was asked for.</summary>
internal sealed class IssuedDirectoryTokens : IDirectoryCredentials
{
    private readonly List<string?> _asked = [];

    /// <summary>Each organisation a token was asked for, null for a directory read whole.</summary>
    public IReadOnlyList<string?> Asked
    {
        get
        {
            lock (_asked)
                return [.. _asked];
        }
    }

    /// <summary>The token issued for <paramref name="organization"/>.</summary>
    public static string For(string? organization) => $"token-for-{organization ?? "directory"}";

    public Task<string> TokenAsync(string? organization, CancellationToken cancellationToken)
    {
        lock (_asked)
            _asked.Add(organization);

        return Task.FromResult(For(organization));
    }
}
