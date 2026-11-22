namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>
/// Which roles each member of a bound group is conferred, keyed by external id.
/// </summary>
/// <remarks>
/// One collection for every directory, because what a binding means is the platform's (ADR010). Only how a group's
/// members are listed is the directory's.
/// </remarks>
internal sealed class RoleConferrals
{
    private readonly Dictionary<string, List<string>> _roles = new(StringComparer.Ordinal);

    public void Confer(string externalId, string role)
    {
        if (!_roles.TryGetValue(externalId, out var roles))
            _roles[externalId] = roles = [];

        if (!roles.Contains(role, StringComparer.OrdinalIgnoreCase))
            roles.Add(role);
    }

    public IReadOnlyList<string> Of(string externalId) => _roles.TryGetValue(externalId, out var roles) ? roles : [];
}
