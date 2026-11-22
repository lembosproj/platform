namespace Lembos.Integrations.Ci;

/// <summary>
/// What a run tells the pipeline: lines in the job log, an error annotation where the CI system reads them, and
/// outputs a later step can use.
/// </summary>
/// <remarks>
/// An annotation is written in the dialect of the CI system that the job runs on. That is GitHub's workflow commands
/// when <c>GITHUB_ACTIONS</c> says the job runs on GitHub, and Azure Pipelines' logging commands when
/// <c>TF_BUILD</c> says it runs on Azure. On any other system no annotation is written, because either dialect is
/// only noise in a log there. fetch-ci.sh makes the same choice for its own errors. Outputs go to the file named by
/// <c>output</c> (<c>LEMBOS_OUTPUT</c>) as <c>name=value</c> lines. That is GitHub's format, and it is plain enough
/// for any other wrapper to translate.
/// </remarks>
internal sealed class PipelineReport(PipelineInputs inputs, TextWriter log, TextWriter errors)
{
    private readonly (string Command, Func<string, string> Escape)? _annotation =
        IsTrue(inputs.SystemVariable("GITHUB_ACTIONS")) ? ("::error title=Lembos::", EscapeForGitHub)
        : IsTrue(inputs.SystemVariable("TF_BUILD")) ? ("##vso[task.logissue type=error]", EscapeForAzure)
        : null;

    public void Line(string line) => log.WriteLine(line);

    public void Failure(string summary, IReadOnlyList<string> details)
    {
        if (_annotation is (var command, var escape))
        {
            // One annotation carrying every line, so the run's summary page shows the platform's words and not
            // only the first of them. Both systems end a command at a newline and read %0A as one.
            var body = string.Join("%0A", [escape(summary), .. details.Select(detail => $"- {escape(detail)}")]);
            log.WriteLine($"{command}{body}");
        }

        errors.WriteLine(summary);
        foreach (var detail in details)
            errors.WriteLine($"  - {detail}");
    }

    public void Output(string name, string value)
    {
        if (inputs.Optional("output") is { } path)
            File.AppendAllText(path, $"{name}={value}{Environment.NewLine}");
    }

    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static string EscapeForGitHub(string value) =>
        value.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");

    // Azure decodes %0D and %0A but not %25, so a percent sign is left as it is rather than shown as %25.
    private static string EscapeForAzure(string value) =>
        value.Replace("\r", "%0D").Replace("\n", "%0A");
}
