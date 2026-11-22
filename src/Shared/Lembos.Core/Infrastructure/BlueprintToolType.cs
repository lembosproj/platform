namespace Lembos.Core.Infrastructure;

/// <summary>
/// The tool that applies a blueprint's level: Terraform or OpenTofu for a module, Helm for a chart. A blueprint
/// declares one for its new levels, each level records the one that applies it, and a group's tool work uses the one
/// its level names.
/// </summary>
public enum BlueprintToolType
{
    Terraform = 1,
    OpenTofu = 2,
    Helm = 3
}

public static class BlueprintToolTypes
{
    /// <summary>
    /// Whether the tool applies a module (HCL with providers, state and a plan) rather than a chart. Every module tool
    /// holds the same things and runs the same way. Only the binary differs.
    /// </summary>
    public static bool IsModuleTool(this BlueprintToolType type) => type is BlueprintToolType.Terraform or BlueprintToolType.OpenTofu;
}
