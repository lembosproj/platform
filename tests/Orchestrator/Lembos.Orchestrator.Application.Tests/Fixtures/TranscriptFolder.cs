using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// The transcript store as a host composes it on disk, over a directory of its own that goes with the test.
/// </summary>
/// <remarks>
/// The real store and the real encryption rather than a fake: what a handler hands the store has to come back out
/// of it, and that is the assertion. One key ring per folder, because an ephemeral ring is its instance — a second
/// one cannot read what the first wrote.
/// </remarks>
internal sealed class TranscriptFolder : IDisposable
{
    public string Root { get; } =
        Path.Combine(Path.GetTempPath(), "lembos-transcript-tests", Guid.NewGuid().ToString("N"));

    public TranscriptProtector Protector { get; } = new(new EphemeralDataProtectionProvider());

    public TranscriptStore Store() => Over(new FileTranscriptObjects(Root));

    /// <summary>The same store over other objects — a bucket's stand-in, for the S3 layout.</summary>
    public TranscriptStore Over(ITranscriptObjects objects, TranscriptsConfig? config = null) =>
        new(objects, Protector, config ?? new TranscriptsConfig(), NullLogger<TranscriptStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
