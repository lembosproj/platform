using System.Reflection;
using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Authorization;

/// <summary>
/// Startup check that every request declares a permission, and that every declared permission exists.
/// </summary>
/// <remarks>
/// Both failures are silent at runtime and expensive in production. A request with no
/// <see cref="RequiresPermissionAttribute"/> is reachable by any authenticated caller. A misspelled permission string
/// parses to nothing and gates nothing, while it looks configured. Failing at startup turns both into a crash on the
/// first deploy, not an incident later.
/// <para>
/// The check covers queries as well as commands. A query with no permission lets any authenticated caller list what
/// it reads. A test also checks the queries, but a test guards a build and not a deployment that skipped it.
/// </para>
/// </remarks>
public static class PermissionRegistry
{
    /// <summary>
    /// Returns one message per problem found across the contract assembly, internal requests too. Empty means every
    /// command and query is gated by a permission the platform actually defines.
    /// </summary>
    public static IReadOnlyList<string> Validate(Assembly contractsAssembly)
    {
        var problems = new List<string>();

        foreach (var requestType in contractsAssembly.GetTypes()
                     .Where(type => type is { IsClass: true, IsAbstract: false })
                     .Where(type => typeof(ICommand).IsAssignableFrom(type) || typeof(IQuery).IsAssignableFrom(type))
                     .OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            var kind = typeof(ICommand).IsAssignableFrom(requestType) ? "command" : "query";

            var attribute = requestType.GetCustomAttribute<RequiresPermissionAttribute>(inherit: false);
            if (attribute is null)
            {
                problems.Add($"{requestType.Name} is {Article.Before(kind)} but declares no [RequiresPermission].");
                continue;
            }

            if (!Permission.IsValid(attribute.Permission))
                problems.Add($"{requestType.Name} requires unknown permission '{attribute.Permission}'.");
        }

        return problems;
    }

    /// <summary>
    /// Throws when <see cref="Validate"/> finds anything. Call it from the composition root at startup.
    /// </summary>
    public static void EnsureValid(Assembly contractsAssembly)
    {
        var problems = Validate(contractsAssembly);
        if (problems.Count > 0)
            throw new InvalidOperationException(
                "Request permission wiring is invalid:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }
}
