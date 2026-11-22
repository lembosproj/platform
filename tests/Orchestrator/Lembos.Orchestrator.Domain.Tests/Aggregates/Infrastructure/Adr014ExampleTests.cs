using System.Text.RegularExpressions;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// That the worked example in ADR014 is a set of rows the platform would actually accept.
/// </summary>
/// <remarks>
/// A design document whose central example would be refused teaches the wrong shape to everyone who
/// reads it, and nothing else in the build would notice — the example drifted twice while the rules
/// around it were being tightened, once into a vocabulary that no longer existed and once into an
/// overridable value with no owner.
/// </remarks>
[TestClass]
public partial class Adr014ExampleTests
{
    /// <summary>Found rather than counted up to, so moving a test project cannot point this at the wrong file.</summary>
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Lembos.slnx was not found above the test directory.");
    }

    /// <summary>The example table's rows, read as the inputs they describe.</summary>
    private static IReadOnlyList<InputDeclaration> Example()
    {
        var adr = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "docs", "architecture-decisions", "adr014-input-provenance.md"));

        var start = adr.IndexOf("`platform/helm-web-service`, as rows", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, "ADR014 no longer carries the helm-web-service example.");

        var rows = adr[start..]
            .Split('\n')
            .SkipWhile(line => !line.StartsWith('|'))
            .TakeWhile(line => line.StartsWith('|'))
            .Skip(2)
            .Select(line => line.Trim().Trim('|').Split('|').Select(cell => cell.Trim()).ToArray())
            .ToList();

        Assert.IsNotEmpty(rows, "ADR014's example table has no rows.");

        return [.. rows.Select(row => new InputDeclaration(
            row[0].Trim('`'),
            Bindings: Bindings(Enum.TryParse<InputProvider>(row[1].Trim('`'), out var whole) ? whole : null, row[2])))];
    }

    /// <summary>
    /// The input's own provider, if the provider column names one rather than summarising its members; then the
    /// answer column — <c>—</c> for none, <c>← `x`</c> for the whole input, <c>`member` Side ← `x`; …</c> for members,
    /// the side or the answer optional. A written answer is a derivation when it says so, a template when it has a
    /// hole, and a reference otherwise.
    /// </summary>
    private static IReadOnlyList<InputBinding> Bindings(InputProvider? whole, string cell)
    {
        if (cell == "—")
            return whole is { } provider ? [InputBinding.Supplied(string.Empty, provider)] : [];

        return
        [
            .. cell.Split(';').Select(part => Answer().Match(part.Trim())).Select(match =>
            {
                Assert.IsTrue(match.Success, $"ADR014's example has a cell this test cannot read: '{cell}'.");

                var path = match.Groups["path"].Value;
                var written = match.Groups["written"].Value;
                InputProvider? provider = match.Groups["provider"].Success
                    ? Enum.Parse<InputProvider>(match.Groups["provider"].Value)
                    : path.Length == 0 ? whole : null;

                if (written.Length == 0)
                    return InputBinding.Supplied(path, provider!.Value);

                var answer = written.StartsWith("derived:", StringComparison.Ordinal)
                    ? InputBinding.FromDerivation(path, written["derived:".Length..])
                    : written.Contains("{{", StringComparison.Ordinal)
                        ? InputBinding.FromTemplate(path, written)
                        : InputBinding.Read(path, written);

                return answer.WithProvider(provider);
            })
        ];
    }

    private static ComponentBlueprint HelmWebService() =>
        new(QualifiedName.Parse("platform/helm-web-service"), BlueprintToolType.Helm, Guid.CreateVersion7(),
            description: null, createdById: null);

    // Why: the example is what an author copies. One the aggregate would refuse is the wrong shape taught in the
    // place people go to learn the right one.
    [TestMethod]
    public void TheExample_WouldBeAccepted()
    {
        // Given
        var inputs = Example();

        // When
        var version = HelmWebService().DraftNewVersion(
            "1.0.0",
            new GitSource("https://example.test/charts", "main"),
            tool: null, description: null, createdByUserId: null, inputs: inputs);

        // Then
        Assert.HasCount(inputs.Count, version.InputsAt(null));
    }

    // Why: the paragraph under the example says a new environment owes this chart nothing. If an input left to the
    // environment crept in, the paragraph would be wrong — and the aggregate would refuse it for a component.
    [TestMethod]
    public void TheExample_LeavesNothingToTheEnvironment_AndSomethingToTheSpec()
    {
        var inputs = Example();

        var providers = inputs.SelectMany(input => input.Bindings ?? []).Select(binding => binding.Provider).ToList();

        Assert.DoesNotContain(InputProvider.Environment, providers);
        Assert.Contains(InputProvider.Spec, providers);
    }

    [GeneratedRegex(@"^(?:`(?<path>[^`]+)`\s*)?(?<provider>Spec|Environment|Config)?\s*(?:←\s*`(?<written>[^`]+)`)?$")]
    private static partial Regex Answer();
}
