using Azure.Storage;
using Azure.Storage.Blobs;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.States;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// The container backend of the transcript store, and of the kept state beside it, against a real Blob Storage API:
/// the Azure emulator the platform already runs, rather than a fake of it (ADR013).
/// </summary>
/// <remarks>
/// The same three things the S3 test asks of a bucket: a missing blob reads as missing rather than as a failure,
/// listing a prefix pages, and a delete by prefix leaves nothing behind.
/// </remarks>
[TestClass]
public class AzureBlobTranscriptStoreTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>The emulator's account and its key, the same public pair that every Azure Storage emulator uses.</summary>
    private const string Account = "devstoreaccount1";

    private const string AccountKey =
        "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    /// <summary>
    /// The account's endpoint, with the account in the path. The SDK reads the account from the path only when the
    /// host is an IP address; with <c>localhost</c> it would take <c>localhost</c> as the account.
    /// </summary>
    private static Uri ServiceUrl() =>
        new UriBuilder(LembosApp.AzureEmulator) { Host = "127.0.0.1", Path = Account }.Uri;

    /// <summary>A container of its own for one test, and the store over it.</summary>
    private async Task<(string Container, AzureBlobTranscriptObjects Objects)> NewContainerAsync()
    {
        var container = $"lembos-orchestrator-{Guid.NewGuid():N}"[..40];

        await new BlobServiceClient(ServiceUrl(), new StorageSharedKeyCredential(Account, AccountKey))
            .CreateBlobContainerAsync(container, cancellationToken: TestContext.CancellationToken);

        return (container, new AzureBlobTranscriptObjects(new AzureBlobTranscriptsConfig
        {
            ServiceUrl = ServiceUrl().ToString(),
            Container = container,
            Prefix = "transcripts/",
            AccountKey = AccountKey
        }));
    }

    // Why: the whole external mode on Azure. A step's chunks go in while it runs, become segments when it ends, are
    // read back by range from the end, and go entirely when retention lets them go.
    [TestMethod]
    public async Task ATranscriptRoundTripsThroughAContainer()
    {
        // Given
        var (container, objects) = await NewContainerAsync();
        var ct = TestContext.CancellationToken;

        var store = new TranscriptStore(
            objects,
            new TranscriptProtector(new EphemeralDataProtectionProvider()),
            NullLogger<TranscriptStore>.Instance);

        var groupExecutionId = Guid.CreateVersion7();
        var stepId = Guid.CreateVersion7();

        // When: more chunks than the 5000 names one listing page holds.
        for (var sequence = 1; sequence <= 5100; sequence++)
            await store.AppendAsync(new TranscriptChunk(groupExecutionId, stepId, 1, sequence, $"line {sequence}\n"), ct);

        var running = await store.ReadAsync(stepId, null, null, 64, ct);
        var seal = await store.SealAsync(stepId, null, ct);

        // Then
        Assert.AreEqual(new TranscriptPosition(1, 5100), running.Through, "Listing stopped at the first page.");
        Assert.IsNotNull(seal);
        Assert.StartsWith($"azblob:{container}/transcripts/", seal.Reference);
        Assert.AreEqual(5100, seal.Lines);

        var tail = await store.ReadAsync(stepId, seal, null, 32, ct);
        Assert.EndsWith("line 5100\n", tail.Text);
        Assert.AreEqual(5100, tail.FirstLine + tail.Text.Count(character => character == '\n') - 1);

        await store.DiscardAsync(stepId, seal.Reference, ct);

        Assert.IsEmpty(await objects.ListAsync(container, "transcripts/", ct));
    }

    // Why: kept state is every attribute of every resource it covers, and nothing else holds it. A version must read
    // back as it was written, deleting one version must leave the others, and a deleted version must read as gone
    // rather than as a failure.
    [TestMethod]
    public async Task KeptStateRoundTripsThroughAContainer()
    {
        // Given
        var (container, objects) = await NewContainerAsync();
        var store = new StateObjectStore(objects, new EphemeralDataProtectionProvider());
        var stateFileId = Guid.CreateVersion7();
        var ct = TestContext.CancellationToken;

        byte[] first = """{"version":4,"serial":1}"""u8.ToArray();
        byte[] second = """{"version":4,"serial":2}"""u8.ToArray();

        // When
        var firstKey = await store.PutAsync(stateFileId, first, ct);
        var secondKey = await store.PutAsync(stateFileId, second, ct);

        // Then
        Assert.StartsWith($"azblob:{container}:states/{stateFileId:N}/", firstKey);
        CollectionAssert.AreEqual(first, await store.GetAsync(firstKey, ct));
        CollectionAssert.AreEqual(second, await store.GetAsync(secondKey, ct));

        await store.DeleteAsync(firstKey, ct);

        Assert.IsNull(await store.GetAsync(firstKey, ct));
        CollectionAssert.AreEqual(second, await store.GetAsync(secondKey, ct), "Deleting one version took another.");
        Assert.IsEmpty(
            await objects.ListAsync(container, "transcripts/", ct),
            "State went under the transcripts' prefix.");
    }
}
