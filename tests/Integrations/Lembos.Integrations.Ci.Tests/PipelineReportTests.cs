namespace Lembos.Integrations.Ci.Tests;

[TestClass]
public class PipelineReportTests
{
    private static (string Log, string Errors) Fail(string? system)
    {
        var environment = new Dictionary<string, string?>();
        if (system is not null)
            environment[system[..system.IndexOf('=')]] = system[(system.IndexOf('=') + 1)..];

        using var log = new StringWriter();
        using var errors = new StringWriter();
        new PipelineReport(new PipelineInputs(environment), log, errors)
            .Failure("The platform refused it: 100% sure.", ["first", "second\nline"]);
        return (log.ToString().TrimEnd(), errors.ToString());
    }

    // Why: the annotation is what a team sees on the run's summary. In another system's dialect it is one more
    // line in a log nobody opens, and the step's failure arrives without its reason.
    [TestMethod]
    [DataRow("GITHUB_ACTIONS=true",
        "::error title=Lembos::The platform refused it: 100%25 sure.%0A- first%0A- second%0Aline",
        DisplayName = "GitHub Actions")]
    [DataRow("TF_BUILD=True",
        "##vso[task.logissue type=error]The platform refused it: 100% sure.%0A- first%0A- second%0Aline",
        DisplayName = "Azure Pipelines")]
    public void AFailure_IsAnnotatedInTheDialectOfTheCiSystemTheJobRunsOn(string system, string annotation)
    {
        // When
        var (log, errors) = Fail(system);

        // Then
        Assert.AreEqual(annotation, log);
        StringAssert.StartsWith(errors, "The platform refused it: 100% sure.");
    }

    [TestMethod]
    public void AFailure_ElsewhereIsWrittenOnlyAsText()
    {
        // When
        var (log, errors) = Fail("GITLAB_CI=true");

        // Then
        Assert.AreEqual(string.Empty, log);
        Assert.Contains("  - first", errors);
    }
}
