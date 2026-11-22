using Lembos.Core.Authorization;
using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>
/// Which directory group confers which built-in role: a group's identifier (a GitHub team slug, an Entra group id)
/// mapped to a role's name.
/// </summary>
/// <remarks>
/// The section's keys are the groups themselves (<c>Directory:RoleBindings:&lt;group&gt;</c>), because the app host
/// and the chart write them that way. So this type is the map itself, not a class that holds one. The loader refuses
/// a key that its type has no property for, so with the map one level down, every Worker given a binding stopped.
/// <para>
/// The platform contract also derives one boolean for the Orchestrator from the same entries, so both ends agree on
/// whether the directory decides roles.
/// </para>
/// </remarks>
public sealed class DirectoryRoleBindingsConfig : Dictionary<string, string>, IValidatableConfig
{
    public const string SectionName = "Directory:RoleBindings";

    public DirectoryRoleBindingsConfig()
    {
    }

    public DirectoryRoleBindingsConfig(IEnumerable<KeyValuePair<string, string>> bindings)
        : base(bindings)
    {
    }

    /// <summary>The built-in roles a group may confer: the ones a person may hold.</summary>
    private static IEnumerable<BuiltInRole> Bindable => BuiltInRoles.All.Where(role => !role.IsMachineOnly);

    public IEnumerable<string> Validate()
    {
        foreach (var (group, role) in this)
        {
            if (string.IsNullOrWhiteSpace(group))
            {
                yield return $"{SectionName} has an entry with no group. The key is the group's identifier — "
                             + "for GitHub, the team slug as it appears in its URL rather than its display name.";
                continue;
            }

            // Checked against the closed set here rather than discovered at assignment time. A typo would
            // otherwise confer nothing, on every run, for as long as nobody noticed that the people in that
            // group could do nothing — and this platform has already been bitten once by a name that two ends
            // agreed on and nothing ever wrote.
            var builtIn = BuiltInRoles.All.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, role, StringComparison.OrdinalIgnoreCase));

            if (builtIn is null)
            {
                yield return $"{SectionName}:{group} names '{role}', which is not a built-in role. "
                             + $"Use one of: {string.Join(", ", Bindable.Select(r => r.Name))}.";
                continue;
            }

            // Refused here as well as skipped by the Orchestrator, because here is where the mistake can be
            // shown to whoever made it. Skipped silently downstream, a binding to Executor would onboard the
            // group with nothing and nobody would learn why.
            if (builtIn.IsMachineOnly)
            {
                yield return $"{SectionName}:{group} names '{builtIn.Name}', which only a service account may "
                             + "hold — it grants permissions no person is given. "
                             + $"Use one of: {string.Join(", ", Bindable.Select(r => r.Name))}.";
            }
        }
    }
}
