namespace Lembos.Integrations.Ci;

/// <summary>A push to the repository the pipeline runs for: what was pushed, and how to tell which files it changed.</summary>
/// <param name="ChangedFiles">The files the pipeline named, one per line. Null when it named none.</param>
/// <param name="Before">The ref's commit before the push; null where the CI system does not say, or says it of another ref.</param>
/// <param name="After">The commit that was pushed.</param>
internal sealed record DocumentationRefresh(
    string Repository,
    string Ref,
    IReadOnlyList<string>? ChangedFiles,
    string? Before,
    string? After)
{
    // What the team gives wins over what the pipeline says of itself, for a repository known by another address. A
    // missing value is named as the input, the only one of the two names a team can set.
    public static DocumentationRefresh Read(PipelineInputs inputs)
    {
        var given = inputs.Optional("ref");
        var own = inputs.Optional("source-ref");

        // The commits are the pipeline's own push. Given another ref, they would name the files of the wrong one.
        var comparable = given is null || own is null || NameOf(given) == NameOf(own);

        return new DocumentationRefresh(
            inputs.Optional("repository") ?? inputs.Optional("source-repository") ?? inputs.Required("repository"),
            given ?? own ?? inputs.Required("ref"),
            inputs.Optional("changed-files")?.Split(
                '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            comparable ? inputs.Optional("source-before") : null,
            inputs.Optional("source-commit"));
    }

    private static string NameOf(string reference) =>
        reference.StartsWith("refs/heads/", StringComparison.Ordinal) ? reference["refs/heads/".Length..]
        : reference.StartsWith("refs/tags/", StringComparison.Ordinal) ? reference["refs/tags/".Length..]
        : reference;
}
