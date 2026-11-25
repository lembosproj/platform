using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// What a module declares, recorded in batches and finished against the counts it was read with, imported into a
/// draft — the rows becoming the module's, who provides them kept where it can be — and what is asked of it (ADR018).
/// </summary>
[TestClass]
public class SourceInterfaceTests
{
    private static readonly BlueprintArtifactSource Source =
        new GitSource("https://github.com/acme/modules", "eks/v1.0.0", "eks");

    private const string Autoscaling =
        """{"type":"object","properties":{"enabled":{"type":"boolean"},"limits":{"type":"object","properties":{"max":{"type":"integer"}}}}}""";

    private static (Blueprint Blueprint, BlueprintVersion Draft) Draft(
        BlueprintToolType tool = BlueprintToolType.Terraform,
        bool environment = false)
    {
        Blueprint blueprint = environment
            ? new EnvironmentBlueprint(QualifiedName.In("platform", "eks"), tool, Guid.CreateVersion7(), null, null)
            : new ResourceBlueprint(QualifiedName.In("platform", "eks"), tool, Guid.CreateVersion7(), null, null);
        var draft = blueprint.DraftNewVersion("1.0.0", copyFrom: null, description: null, createdByUserId: null);
        Found(blueprint, draft, Source, "sha256:a", environment ? EnvironmentLevel.Foundation : null);
        return (blueprint, draft);
    }

    private static void Found(
        Blueprint blueprint, BlueprintVersion draft, BlueprintArtifactSource source, string digest, EnvironmentLevel? level = null)
    {
        blueprint.ProposeDraftSource(draft.Id, level, source, null);
        blueprint.RecordDraftSourceCheck(draft.Id, source, BlueprintVersionAvailability.Available, null, digest, DateTimeOffset.UtcNow);
    }

    private static SourceInterface Read(
        Blueprint blueprint,
        BlueprintVersion draft,
        IReadOnlyList<ObservedInput> inputs,
        IReadOnlyList<ObservedOutput>? outputs = null,
        EnvironmentLevel? level = null)
    {
        var observed = SourceInterface.Observe(blueprint.Id, draft.Id, level, null);
        observed.Begin(draft.ToolAt(level)!.Source!, "sha256:a", publishesOutputs: true, null);
        observed.Append("sha256:a", inputs, outputs ?? [], null);
        observed.Finish("sha256:a", inputs.Count, outputs?.Count ?? 0, null);
        return observed;
    }

    // ── The observation ──

    // Why: a chart's hundreds of values arrive over several requests, and importing from a reading half recorded
    // would offer an author a module with inputs missing.
    [TestMethod]
    public void AReading_IsReadOnlyOnceFinished_AndRefusesAnotherReadingsBatch()
    {
        // Given
        var (blueprint, draft) = Draft();
        var observed = SourceInterface.Observe(blueprint.Id, draft.Id, level: null, null);
        observed.Begin(draft.Tool.Source!, "sha256:a", publishesOutputs: true, null);

        // When
        observed.Append("sha256:a", [new ObservedInput("a", 0, null, true, null, null)], [], null);
        var halfway = observed.State;
        var stray = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            observed.Append("sha256:b", [new ObservedInput("b", 1, null, true, null, null)], [], null));
        observed.Append("sha256:a", [new ObservedInput("b", 1, null, true, null, null)], [], null);
        observed.Finish("sha256:a", expectedInputs: 2, expectedOutputs: 0, null);

        // Then
        Assert.AreEqual(SourceInterfaceState.Reading, halfway);
        Assert.Contains("sha256:b", stray.Message);
        Assert.AreEqual(SourceInterfaceState.Read, observed.State);
        Assert.HasCount(2, observed.Inputs);
    }

    // Why: the worker's HTTP client retries a request whose answer it lost; a batch already stored sent again
    // threw "already recorded" — or, the last one, "the reading is Read" — and failed an import that had worked.
    [TestMethod]
    public void ABatchSentAgain_RecordsNothing_EvenOnceTheReadingIsRead()
    {
        // Given
        var (blueprint, draft) = Draft();
        var observed = SourceInterface.Observe(blueprint.Id, draft.Id, level: null, null);
        observed.Begin(draft.Tool.Source!, "sha256:a", publishesOutputs: true, null);
        observed.Append("sha256:a", [new ObservedInput("a", 0, null, true, null, null)], [], null);

        // When
        observed.Append("sha256:a", [new ObservedInput("a", 0, null, true, null, null)], [], null);
        observed.Append("sha256:a", [new ObservedInput("b", 1, null, true, null, null)], [], null);
        observed.Finish("sha256:a", expectedInputs: 2, expectedOutputs: 0, null);
        observed.Append("sha256:a", [new ObservedInput("b", 1, null, true, null, null)], [], null);
        observed.Finish("sha256:a", expectedInputs: 2, expectedOutputs: 0, null);

        // Then
        Assert.AreEqual(SourceInterfaceState.Read, observed.State);
        Assert.HasCount(2, observed.Inputs);
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            observed.Append("sha256:a", [new ObservedInput("b", 1, """{"type":"string"}""", true, null, null)], [], null));
    }

    // Why: a chart reports no outputs of its own, and one claiming some would propose removing every mapping its
    // author wrote.
    [TestMethod]
    public void AToolWithNoOutputsOfItsOwn_ReportsNone()
    {
        var (blueprint, draft) = Draft(BlueprintToolType.Helm);
        var observed = SourceInterface.Observe(blueprint.Id, draft.Id, level: null, null);
        observed.Begin(draft.Tool.Source!, "sha256:a", publishesOutputs: false, null);

        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            observed.Append("sha256:a", [], [new ObservedOutput("url", 0, null, null, false)], null));
    }

    // Why: the last batch's recording is what says a reading is whole; one finished short of what the module was read
    // with would offer an import a module with rows missing.
    [TestMethod]
    public void AReading_FinishedShortOfItsCounts_IsRefused()
    {
        // Given
        var (blueprint, draft) = Draft();
        var observed = SourceInterface.Observe(blueprint.Id, draft.Id, level: null, null);
        observed.Begin(draft.Tool.Source!, "sha256:a", publishesOutputs: true, null);
        observed.Append("sha256:a", [new ObservedInput("a", 0, null, true, null, null)], [], null);

        // When
        var finish = () => observed.Finish("sha256:a", expectedInputs: 2, expectedOutputs: 0, null);

        // Then
        Assert.Contains("found 2 inputs", Assert.ThrowsExactly<OrchestratorDomainException>(finish).Message);
        Assert.AreEqual(SourceInterfaceState.Reading, observed.State);
    }

    // Why: a chart can nest values without bound, and one row's type travels whole to the editor that shows it.
    [TestMethod]
    public void AnObservedType_IsCutBelowTheDepthLimit()
    {
        var deep = """{"type":"object","properties":{"a":{"type":"object","properties":{"b":{"type":"object","properties":{"c":{"type":"object","properties":{"d":{"type":"object","properties":{"e":{"type":"string"}}}}}}}}}}}""";

        var input = new ObservedInput("deep", 0, deep, false, null, null);

        StringAssert.Contains(input.TypeSchema, "\"c\":{\"type\":\"object\",\"properties\":{\"d\":{\"type\":\"object\"}}}");
        Assert.DoesNotContain("\"e\"", input.TypeSchema!);
    }

    // ── The difference, and importing it ──

    // Why: the diff is what an author chooses from; an input shown as changed that import would treat differently is
    // the editor lying.
    [TestMethod]
    public void TheDifference_NamesWhatTheModuleAdds_Changes_AndNoLongerDeclares()
    {
        // Given
        var (blueprint, draft) = Draft();
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "region", """{"type":"string"}""", required: true), null);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "size", """{"type":"string"}"""), null);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "legacy"), null);

        var observed = Read(blueprint, draft,
        [
            new ObservedInput("region", 0, """{ "type": "string" }""", true, "Where.", null),
            new ObservedInput("size", 1, """{"type":"integer"}""", false, null, "2"),
            new ObservedInput("zones", 2, """{"type":"integer"}""", false, null, "3")
        ]);

        // When
        var differences = SourceInterfaceImport.InputDifferences(draft, observed);

        // Then — region differs only by its spacing and a description the author has not written, which is a change.
        Assert.AreSequenceEqual(
            ["region:Changed", "size:Changed", "zones:Added", "legacy:Removed"], differences.Select(change => $"{change.Name}:{change.Change}").ToList(), SequenceOrder.InAnyOrder);
    }

    // Why: importing is the author taking the module's word for what they chose and keeping their own for the rest —
    // who provides a value is theirs to say, so a new input starts as the editor starts one, and what they bound
    // survives where the module's new type still has the place.
    [TestMethod]
    public void Importing_AddsAsTheEditorWould_KeepsWhatWasBound_AndRemovesWhatTheModuleDropped()
    {
        // Given
        var (blueprint, draft) = Draft();
        blueprint.AddDraftInput(draft.Id, null, new InputDeclaration("size", """{"type":"string"}""",
            Bindings: [InputBinding.Read(string.Empty, "environment.name").WithProvider(InputProvider.Spec)]), null);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "legacy"), null);

        var observed = Read(blueprint, draft,
        [
            new ObservedInput("size", 0, """{"type":"string","enum":["s","m"]}""", true, "The size.", "\"s\""),
            new ObservedInput("autoscaling", 1, Autoscaling, false, null, null)
        ]);

        // When
        var result = SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: true, outputs: false, null);

        // Then
        Assert.AreEqual("Inputs: added autoscaling; changed size (type, required, default, description); removed legacy.", result.Describe());

        var size = draft.FindInput(level: null, "size")!;
        Assert.IsTrue(size.Required);
        Assert.AreEqual("\"s\"", size.DeclaredDefault);
        Assert.AreEqual("environment.name", size.Bindings.Single().Expression?.ToString());

        var autoscaling = draft.FindInput(level: null, "autoscaling")!;
        Assert.AreSequenceEqual(
            ["enabled", "limits.max"], autoscaling.Bindings.Where(binding => binding.Provider == InputProvider.Spec).Select(binding => binding.Path).ToList(), SequenceOrder.InAnyOrder);

        Assert.IsNull(draft.FindInput(level: null, "legacy"));
    }

    // Why: an environment blueprint's inputs are answered by its environment. Imported as the spec's, each new one had
    // to be moved by hand, and one left as it came asked every spec for a value it has no business giving.
    [TestMethod]
    public void OnAnEnvironmentBlueprint_WhatTheModuleAdds_IsTheEnvironments()
    {
        // Given
        const EnvironmentLevel foundation = EnvironmentLevel.Foundation;
        var (blueprint, draft) = Draft(environment: true);
        blueprint.AddDraftInput(draft.Id, foundation, new InputDeclaration("autoscaling",
            """{"type":"object","properties":{"enabled":{"type":"boolean"}}}""",
            Bindings: [InputBinding.Supplied("enabled", InputProvider.Spec)]), null);

        var observed = Read(blueprint, draft,
        [
            new ObservedInput("node_count", 0, """{"type":"number"}""", false, null, "1"),
            new ObservedInput("autoscaling", 1, Autoscaling, false, null, null)
        ], level: foundation);

        // When
        SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: true, outputs: false, null);

        // Then
        Assert.AreEqual(InputProvider.Environment, draft.FindInput(foundation, "node_count")!.Bindings.Single().Provider);

        var autoscaling = draft.FindInput(foundation, "autoscaling")!.Bindings
            .ToDictionary(binding => binding.Path, binding => binding.Provider);
        Assert.AreEqual(InputProvider.Spec, autoscaling["enabled"], "What the author chose is kept.");
        Assert.AreEqual(InputProvider.Environment, autoscaling["limits.max"]);
    }

    // Why: a module's outputs are what other blueprints read; one the module stopped publishing must be offered for
    // removal, and one an environment declares or a chart maps is nobody's module's to remove.
    [TestMethod]
    public void OutputsAreComparedWithThoseTheModulePublishesItself()
    {
        // Given
        var (blueprint, draft) = Draft();
        blueprint.AddDraftOutput(draft.Id, null, new OutputDeclaration("endpoint", """{"type":"string"}"""), null);
        blueprint.AddDraftOutput(draft.Id, null, new OutputDeclaration("old_arn"), null);

        var observed = Read(blueprint, draft, [],
        [
            new ObservedOutput("endpoint", 0, """{"type":"string"}""", null, sensitive: false),
            new ObservedOutput("password", 1, null, "The admin password.", sensitive: true)
        ]);

        // When
        var differences = SourceInterfaceImport.OutputDifferences(draft, observed);
        SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: false, outputs: true, null);

        // Then
        Assert.AreSequenceEqual(
            ["password:Added", "old_arn:Removed"], differences.Select(change => $"{change.Name}:{change.Change}").ToList(), SequenceOrder.InAnyOrder);
        Assert.IsTrue(draft.OutputsAt(null).Single(output => output.Name == "password").Sensitive);
        Assert.DoesNotContain(output => output.Name == "old_arn", draft.OutputsAt(null));
    }

    // Why: an output block declares no type, so what an earlier version's instance reported is offered where neither the
    // module nor the row says one. An author's own type is theirs: replaced by what an apply found, a type somebody chose
    // on purpose would change with no one asking.
    [TestMethod]
    public void AReportedType_TypesAnUntypedOutput_AndNeverReplacesTheAuthors()
    {
        // Given
        var (blueprint, draft) = Draft();
        blueprint.AddDraftOutput(draft.Id, null, new OutputDeclaration("endpoint"), null);
        blueprint.AddDraftOutput(draft.Id, null, new OutputDeclaration("port", """{"type":"integer"}"""), null);
        var observed = Read(blueprint, draft, [],
        [
            new ObservedOutput("endpoint", 0, null, null, sensitive: false),
            new ObservedOutput("port", 1, null, null, sensitive: false),
            new ObservedOutput("arn", 2, null, null, sensitive: false)
        ]);
        var reported = new Dictionary<string, string>
        {
            ["endpoint"] = """{"type":"string"}""",
            ["port"] = """{"type":"number"}""",
            ["arn"] = """{"type":"string"}"""
        };

        // When
        var differences = SourceInterfaceImport.OutputDifferences(draft, observed, reported);
        SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: false, outputs: true, null, reported);

        // Then
        Assert.AreSequenceEqual(
            ["endpoint:Changed", "arn:Added"], differences.Select(change => $"{change.Name}:{change.Change}").ToList(), SequenceOrder.InAnyOrder);
        Assert.AreEqual("""{"type":"string"}""", draft.OutputsAt(null).Single(output => output.Name == "endpoint").TypeSchema);
        Assert.AreEqual("""{"type":"integer"}""", draft.OutputsAt(null).Single(output => output.Name == "port").TypeSchema);
        Assert.AreEqual("""{"type":"string"}""", draft.OutputsAt(null).Single(output => output.Name == "arn").TypeSchema);
    }

    // Why: a reading of an earlier source describes another module; importing its rows would write a draft that
    // does not match what it now runs.
    [TestMethod]
    public void Importing_IsRefused_FromAReadingOfAnotherSource_OrOneStillArriving()
    {
        // Given
        var (blueprint, draft) = Draft();
        var observed = Read(blueprint, draft, [new ObservedInput("a", 0, null, false, null, null)]);
        var moved = new GitSource(Source.Address, "eks/v2.0.0", "eks");
        Found(blueprint, draft, moved, "sha256:b");

        var arriving = SourceInterface.Observe(blueprint.Id, draft.Id, level: null, null);
        arriving.Begin(draft.Tool.Source!, "sha256:b", publishesOutputs: true, null);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: true, outputs: false, null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            SourceInterfaceImport.Apply(blueprint, draft.Id, arriving, inputs: true, outputs: false, null));
    }

    // Why: a member an author deliberately left to the module's default must not turn into a question for every
    // spec on the next import, and a member the module newly declares has to be asked of someone.
    [TestMethod]
    public void AMemberTheModuleAdds_IsTheSpecs_AndOneLeftUnbound_StaysUnbound()
    {
        // Given
        var (blueprint, draft) = Draft();
        blueprint.AddDraftInput(draft.Id, null, new InputDeclaration("tags",
            """{"type":"object","properties":{"env":{"type":"string"},"owner":{"type":"string"}}}""",
            Bindings: [InputBinding.Supplied("owner", InputProvider.Spec)]), null);

        var observed = Read(blueprint, draft,
        [
            new ObservedInput("tags", 0,
                """{"type":"object","properties":{"env":{"type":"string"},"owner":{"type":"string"},"team":{"type":"string"}}}""",
                false, null, null)
        ]);

        // When
        SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: true, outputs: false, null);

        // Then
        Assert.AreSequenceEqual(
            ["owner", "team"], draft.FindInput(level: null, "tags")!.Bindings.Select(binding => binding.Path).ToList(), SequenceOrder.InAnyOrder);
    }

    // Why: a member whose $ref points at nothing is still a member the type names, and still listed as a place a value
    // sits. Read as not described, the author's binding at it was dropped on re-import, silently, and the member left
    // to the module's default.
    [TestMethod]
    public void ABindingAtAMemberWhoseRefPointsNowhere_IsKept()
    {
        // Given
        var (blueprint, draft) = Draft(BlueprintToolType.Helm);
        blueprint.AddDraftInput(draft.Id, null, new InputDeclaration("tags",
            """{"type":"object","properties":{"owner":{"type":"string"}}}""",
            Bindings: [InputBinding.Read("owner", "environment.name").WithProvider(InputProvider.Spec)]), null);

        var observed = Read(blueprint, draft,
        [
            new ObservedInput("tags", 0, """{"type":"object","properties":{"owner":{"$ref":"#/$defs/missing"}}}""", false, null, null)
        ]);

        // When
        SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: true, outputs: false, null);

        // Then
        Assert.AreEqual(
            "environment.name", draft.FindInput(level: null, "tags")!.Bindings.Single(binding => binding.Path == "owner").Expression?.ToString());
    }

    // Why: a Terraform output declares no type, and an untyped variable none either; a module silent about a type
    // has not said it is `any`, and taking that as its word wiped every type an author had written — and reported
    // each wipe as a change, so a second import never settled to "already matched".
    [TestMethod]
    public void ATypeTheModuleDoesNotDeclare_IsKept_AndASecondImportFindsNothingToDo()
    {
        // Given
        var (blueprint, draft) = Draft();
        blueprint.AddDraftOutput(draft.Id, null, new OutputDeclaration("port", """{"type":"integer"}"""), null);

        var observed = Read(blueprint, draft, [], [new ObservedOutput("port", 0, null, "The port.", sensitive: false)]);

        // When
        var first = SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: false, outputs: true, null);
        var second = SourceInterfaceImport.Apply(blueprint, draft.Id, observed, inputs: false, outputs: true, null);

        // Then
        Assert.AreEqual("Outputs: changed port (description).", first.Describe());
        Assert.AreEqual("Outputs: already matched.", second.Describe());
        Assert.AreEqual("""{"type":"integer"}""", draft.OutputsAt(null).Single().TypeSchema);
    }

    // ── The request ──

    // Why: the inputs and outputs sheets each ask on their own; a second ask while the first waits must not drop
    // what the first asked for, and asking for another source starts over.
    [TestMethod]
    public void AnImportAskedAgain_JoinsTheWaitingOne_ForTheSameSourceOnly()
    {
        // Given
        var (blueprint, draft) = Draft();
        var observed = SourceInterface.Observe(blueprint.Id, draft.Id, level: null, null);
        var moved = new GitSource(Source.Address, "eks/v2.0.0", "eks");

        // When
        observed.RequestImport(draft.Tool.Source!, inputs: true, outputs: false, null);
        observed.RequestImport(draft.Tool.Source!, inputs: false, outputs: true, null);
        var joined = (observed.ImportsInputs, observed.ImportsOutputs);

        observed.RequestImport(moved, inputs: false, outputs: true, null);

        // Then
        Assert.AreEqual((true, true), joined);
        Assert.AreEqual((false, true), (observed.ImportsInputs, observed.ImportsOutputs));
        Assert.AreEqual(SourceInterfaceState.Unread, observed.State);
        Assert.IsNotNull(observed.ReadRequestedAt, "An import asks for a reading.");
    }

    // Why: an ask stands only while an answer is on its way; one an ended inspect could not answer would read as a
    // reading on its way for good, and an import as waiting for ever.
    [TestMethod]
    public void TheEndOfAnInspect_ClosesTheAsksItWasMadeFor_AndLeavesOneMadeSince()
    {
        // Given
        var (blueprint, draft) = Draft();
        var observed = SourceInterface.Observe(blueprint.Id, draft.Id, level: null, null);
        observed.RequestImport(draft.Tool.Source!, inputs: true, outputs: false, null);
        var inspectMadeAt = DateTimeOffset.UtcNow;

        // When
        observed.CloseReadRequests(upTo: inspectMadeAt);
        var closed = (observed.ReadRequestedAt, observed.IsImportPending);

        observed.RequestReading(null);
        observed.CloseReadRequests(upTo: inspectMadeAt);

        // Then
        Assert.AreEqual((null, false), closed);
        Assert.IsNotNull(observed.ReadRequestedAt);
    }
}
