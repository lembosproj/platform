namespace Lembos.Integrations.Ci;

/// <summary>What the program can be asked to do. Each wrapper passes one of these names.</summary>
internal static class PipelineCommands
{
    public const string PublishArtifact = "publish-artifact";
    public const string RefreshDocumentation = "refresh-documentation";

    public static readonly IReadOnlyList<string> All = [PublishArtifact, RefreshDocumentation];
}
