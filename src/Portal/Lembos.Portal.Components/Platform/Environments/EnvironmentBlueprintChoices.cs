using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Platform.Environments;

/// <summary>
/// The environment blueprint versions that an environment version may be built from, as a sheet offers them.
/// </summary>
internal static class EnvironmentBlueprintChoices
{
    /// <summary>
    /// Published and deprecated versions, each labelled with its blueprint and tag. <paramref name="current"/> is
    /// offered whatever its status, so a sheet opens on what the version is built from now.
    /// </summary>
    public static IReadOnlyList<(Guid Id, string Label)> Of(IGetEnvironmentBlueprintVersionChoicesResult? choices, Guid? current = null) =>
    [
        .. (choices?.BlueprintsConnection?.Nodes ?? [])
            .SelectMany(blueprint => blueprint.Versions
                .Where(version => version.Status is VersionStatus.Published or VersionStatus.Deprecated || version.Id == current)
                .Select(version => (version.Id,
                    $"{blueprint.QualifiedName} · {version.VersionTag}{(version.IsRunnable ? string.Empty : " · not runnable")}")))
    ];
}
