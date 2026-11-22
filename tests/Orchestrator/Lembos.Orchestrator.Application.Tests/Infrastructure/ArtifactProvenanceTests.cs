using Lembos.Orchestrator.Application.Infrastructure.Artifacts;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>Where a build came from, as its page links it.</summary>
[TestClass]
public sealed class ArtifactProvenanceTests
{
    // Why: a commit's own page is where a reader checks what a build holds. Each host spells that address its own way,
    // and a guess at an unknown host's would link a page that does not exist.
    [TestMethod]
    [DataRow("https://github.com/lembosproj/northwind", "https://github.com/lembosproj/northwind/commit/bc7f729")]
    [DataRow("https://github.com/lembosproj/northwind.git/", "https://github.com/lembosproj/northwind/commit/bc7f729")]
    [DataRow("https://gitlab.com/northwind/apps", "https://gitlab.com/northwind/apps/-/commit/bc7f729")]
    [DataRow("https://bitbucket.org/northwind/apps", "https://bitbucket.org/northwind/apps/commits/bc7f729")]
    [DataRow("https://git.northwind.example/apps", null)]
    [DataRow("git@github.com:lembosproj/northwind.git", null)]
    public void ACommitIsLinked_WhereItsHostsAddressForOneIsKnown(string repository, string? expected)
    {
        // When
        var provenance = new ArtifactProvenanceDto(repository, "bc7f729");

        // Then
        Assert.AreEqual(expected, provenance.SourceCommitUrl);
    }
}
