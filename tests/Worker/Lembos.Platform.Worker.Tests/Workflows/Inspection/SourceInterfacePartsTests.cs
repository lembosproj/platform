using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;
using Lembos.Platform.Worker.Workflows.Inspection;

namespace Lembos.Platform.Worker.Tests.Workflows.Inspection;

/// <summary>
/// The parts an inspect's reading is sent in: what each says of the fetch and the reading, and how the rows are split
/// between them (ADR018).
/// </summary>
/// <remarks>
/// The Orchestrator begins a reading with whichever part arrives first and finishes it with the last, held to the counts
/// the parts carry. A part missing the header, a batch miscounted, or a reading sent as no part at all leaves the
/// inspect's steps open and an author's import waiting, with nothing failing anywhere.
/// </remarks>
[TestClass]
public sealed class SourceInterfacePartsTests
{
    private static readonly Guid GroupExecutionId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000e1");
    private static readonly Guid VersionId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000e2");

    private static readonly ArtifactCoordinate Source =
        new("Git", "https://github.com/acme/modules", Package: null, "main", Digest: null, "eks", VersionId);

    private static readonly ArtifactProbeResult Fetched = new(BlueprintVersionAvailability.Available, null, "0d1f2e3c");

    private static SourceInterfaceReading Module(int inputs, int outputs) => new(
        [.. Enumerable.Range(0, inputs).Select(index => new DiscoveredInput($"input_{index}", null, Required: false, null, null))],
        [.. Enumerable.Range(0, outputs).Select(index => new DiscoveredOutput($"output_{index}", null, null, Sensitive: false))],
        PublishesOutputs: true,
        [new DiscoveredProvider("aws", "hashicorp/aws", Alias: null)]);

    private static IReadOnlyList<RecordSourceInterfaceInput> Parts(
        ArtifactProbeResult found,
        SourceInterfaceReading? reading,
        string? unreadable = null) =>
        SourceInterfaceReader.Parts(GroupExecutionId, Source, found, reading, unreadable);

    // Why: whichever part arrives first begins the reading, and an activity run again sends them all again — a part
    // without the header could begin it with no counts to finish against and no providers to write to the draft.
    [TestMethod]
    public void EveryPart_CarriesTheSameHeader()
    {
        // When
        var parts = Parts(Fetched, Module(inputs: 120, outputs: 3));

        // Then
        Assert.HasCount(3, parts);

        foreach (var part in parts)
        {
            Assert.AreEqual(GroupExecutionId, part.GroupExecutionId);
            Assert.AreEqual("https://github.com/acme/modules", part.ReadFrom.Git!.Url);
            Assert.AreEqual("main", part.ReadFrom.Git.Ref);
            Assert.AreEqual("eks", part.ReadFrom.Git.Path);
            Assert.AreEqual("Available", part.FetchStatus);
            Assert.AreEqual("0d1f2e3c", part.Digest);
            Assert.IsTrue(part.PublishesOutputs);
            Assert.AreEqual(120, part.ExpectedInputs);
            Assert.AreEqual(3, part.ExpectedOutputs);
            Assert.AreEqual(3, part.Batches);
            Assert.AreEqual("hashicorp/aws", part.Providers!.Single().Source);
            Assert.IsNull(part.Unreadable);
        }
    }

    // Why: the last part's recording is held to the counts. Rows split unevenly, or batches counted from the inputs alone,
    // would finish a reading short of its outputs — or never finish it.
    [TestMethod]
    public void Rows_AreSentFiftyAtATime_InTheOrderDeclared_AndEveryBatchCounted()
    {
        // When
        var parts = Parts(Fetched, Module(inputs: 120, outputs: 60));

        // Then
        Assert.AreSequenceEqual([0, 1, 2], [.. parts.Select(part => part.Batch ?? -1)]);
        Assert.AreSequenceEqual([50, 50, 20], [.. parts.Select(part => part.Inputs!.Count)]);
        Assert.AreSequenceEqual([50, 10, 0], [.. parts.Select(part => part.Outputs!.Count)]);
        Assert.AreSequenceEqual(
            [.. Enumerable.Range(0, 120)], [.. parts.SelectMany(part => part.Inputs!).Select(input => input.Order)]);
    }

    // Why: a module that declares nothing has still been read. Sent as no part, its steps would stay open and an import
    // of it would wait for ever.
    [TestMethod]
    public void AModuleDeclaringNothing_IsOnePart()
    {
        // When
        var part = Parts(Fetched, Module(inputs: 0, outputs: 0)).Single();

        // Then
        Assert.AreEqual(0, part.Batch);
        Assert.AreEqual(1, part.Batches);
        Assert.AreEqual(0, part.ExpectedInputs);
        Assert.IsEmpty(part.Inputs!);
        Assert.IsEmpty(part.Outputs!);
        Assert.IsNull(part.Unreadable);
    }

    // Why: a source that could not be fetched is the inspect's answer, not its failure. One part saying what the fetch
    // found ends the reading, and tells an author waiting on an import why nothing was imported.
    [TestMethod]
    public void ASourceThatCouldNotBeFetched_IsOnePart_SayingWhatTheFetchFound()
    {
        // Given
        var found = new ArtifactProbeResult(
            BlueprintVersionAvailability.NotFound, "'eks' does not exist in https://github.com/acme/modules at main.", "9a8b7c");

        // When
        var part = Parts(found, reading: null).Single();

        // Then
        Assert.AreEqual("NotFound", part.FetchStatus);
        Assert.AreEqual("'eks' does not exist in https://github.com/acme/modules at main.", part.FetchMessage);
        Assert.AreEqual("9a8b7c", part.Digest);
        Assert.AreEqual(1, part.Batches);
        Assert.IsNull(part.Unreadable);
        Assert.IsNull(part.Inputs);
    }

    // Why: a module fetched and not readable is a reading that ended, not a fetch that failed; the part says why, at the
    // digest it was fetched at.
    [TestMethod]
    public void AModuleThatCouldNotBeRead_IsOnePart_SayingWhy()
    {
        // When
        var part = Parts(Fetched, reading: null, unreadable: "variables.tf could not be read: unexpected '}'").Single();

        // Then
        Assert.AreEqual("Available", part.FetchStatus);
        Assert.AreEqual("0d1f2e3c", part.Digest);
        Assert.AreEqual("variables.tf could not be read: unexpected '}'", part.Unreadable);
        Assert.AreEqual(1, part.Batches);
        Assert.IsNull(part.Inputs);
    }
}
