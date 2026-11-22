using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// What a blueprint narrows an input to beyond its tool's type: only ever narrower, written into the type a value is
/// held to, and kept by an import wherever the module's new type still takes it (ADR014).
/// </summary>
[TestClass]
public class InputLimitTests
{
    private const string Size = """{"type":"string","enum":["small","medium","large"]}""";

    private static InputDefinition Input(string? type, params InputLimit[] limits) =>
        InputDefinition.From(Declare.SuppliedBy(InputProvider.Spec, "size", type) with { Limits = limits });

    // Why: a limit is how the platform narrows what a spec may ask of a module, so a value a spec sends must be held
    // to it as to the module's own type, wherever values are checked.
    [TestMethod]
    public void ALimit_IsWrittenIntoTheTypeAValueIsHeldTo()
    {
        // Given
        var replicas = InputDefinition.From(Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer","minimum":0}""") with
        {
            Limits = [new InputLimit(string.Empty, LimitKeyword.Maximum, "20")]
        });

        // Then
        Assert.AreEqual("""{"type":"integer","minimum":0}""", replicas.TypeSchema);
        Assert.AreEqual("""{"type":"integer","minimum":0,"maximum":20}""", replicas.CheckedTypeSchema);
    }

    // Why: a limit that widened the module's type would offer a spec a value the module refuses at plan, the failure
    // limits exist to bring forward.
    [TestMethod]
    public void ALimit_NarrowsTheType_AndNeverWidensIt()
    {
        // Given, when, then
        Assert.AreSequenceEqual(["small", "medium"],
            System.Text.Json.Nodes.JsonNode.Parse(Input(Size, new InputLimit(string.Empty, LimitKeyword.Enum, """["small","medium"]""")).CheckedTypeSchema!)!["enum"]!
                .AsArray().Select(value => value!.ToString()).ToList());

        Assert.Contains("is not one of them",
            Assert.ThrowsExactly<OrchestratorDomainException>(() => Input(Size, new InputLimit(string.Empty, LimitKeyword.Enum, """["huge"]"""))).Message);
        Assert.Contains("never lowers it",
            Assert.ThrowsExactly<OrchestratorDomainException>(() =>
                Input("""{"type":"integer","minimum":1}""", new InputLimit(string.Empty, LimitKeyword.Minimum, "0"))).Message);
        Assert.Contains("never raises it",
            Assert.ThrowsExactly<OrchestratorDomainException>(() =>
                Input("""{"type":"string","maxLength":10}""", new InputLimit(string.Empty, LimitKeyword.MaxLength, "20"))).Message);
        Assert.Contains("a second cannot be said",
            Assert.ThrowsExactly<OrchestratorDomainException>(() =>
                Input("""{"type":"string","pattern":"^a"}""", new InputLimit(string.Empty, LimitKeyword.Pattern, "\"^ab\""))).Message);
    }

    // Why: a limit of the wrong kind, at a place the type does not have, or a range nothing is in, would be stored and
    // then refuse every value a spec could send.
    [TestMethod]
    public void ALimitTheTypeCannotTake_IsRefusedAndSaysWhy()
    {
        Assert.Contains("maxLength limits a string",
            Assert.ThrowsExactly<OrchestratorDomainException>(() =>
                Input("""{"type":"integer"}""", new InputLimit(string.Empty, LimitKeyword.MaxLength, "3"))).Message);
        Assert.Contains("not a place the type describes",
            Assert.ThrowsExactly<OrchestratorDomainException>(() =>
                Input("""{"type":"object","properties":{"cpu":{"type":"string"}}}""", new InputLimit("memory", LimitKeyword.MaxLength, "3"))).Message);
        Assert.Contains("so no value would fit",
            Assert.ThrowsExactly<OrchestratorDomainException>(() => Input("""{"type":"string"}""",
                new InputLimit(string.Empty, LimitKeyword.MinLength, "5"), new InputLimit(string.Empty, LimitKeyword.MaxLength, "3"))).Message);
        Assert.Contains("is a count",
            Assert.ThrowsExactly<OrchestratorDomainException>(() =>
                Input("""{"type":"array","items":{"type":"string"}}""", new InputLimit(string.Empty, LimitKeyword.MaxItems, "-1"))).Message);

        // A member and a list's items are places of their own.
        var ports = InputDefinition.From(Declare.SuppliedBy(InputProvider.Spec, "ports",
            """{"type":"object","properties":{"names":{"type":"array","items":{"type":"string"}}}}""") with
        {
            Limits = [new InputLimit("names.[]", LimitKeyword.MaxLength, "15"), new InputLimit("names", LimitKeyword.MaxItems, "4")]
        });
        Assert.AreEqual(2, ports.Limits.Count);
    }

    // Why: an import takes the module's type again; dropping the blueprint's limits with it would undo a platform
    // decision every time a module is re-read, and keeping one the new type no longer has room for would refuse the import.
    [TestMethod]
    public void AnImport_KeepsEachLimitTheNewTypeTakes_AndLetsTheRestGo()
    {
        // Given
        var limits = new[]
        {
            new InputLimit(string.Empty, LimitKeyword.Enum, """["small","medium"]"""),
            new InputLimit("[]", LimitKeyword.MaxLength, "3")
        };

        // When
        var kept = InputLimits.KeptFor("size", """{"type":"string","enum":["small","medium","large","huge"]}""", limits);
        var narrower = InputLimits.KeptFor("size", """{"type":"string","enum":["large"]}""", limits);

        // Then
        Assert.AreSequenceEqual([LimitKeyword.Enum], kept.Select(limit => limit.Keyword).ToList());
        Assert.IsEmpty(narrower);
    }
}
