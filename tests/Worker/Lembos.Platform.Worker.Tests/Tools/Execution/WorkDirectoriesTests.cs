using Lembos.Platform.Worker.Tools.Execution;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// A run's working directory: made fresh per pass, removed after it, and swept when a crash left one behind.
/// </summary>
[TestClass]
public class WorkDirectoriesTests
{
    private string _parent = null!;

    [TestInitialize]
    public void Setup() => _parent = System.IO.Directory.CreateTempSubdirectory("lembos-run-directories-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        if (System.IO.Directory.Exists(_parent))
            System.IO.Directory.Delete(_parent, recursive: true);
    }

    // Why: a run's directory holds its variables, its plan and, for Helm, a credentialed kubeconfig; one left after
    // the pass is a secret on the worker's disk that nothing will ever read again.
    [TestMethod]
    public void APassesDirectory_IsGoneOnceRemoved()
    {
        // Given
        var runId = Guid.NewGuid();
        var root = WorkDirectories.Open(_parent, runId, NullLogger.Instance);
        File.WriteAllText(Path.Combine(root, "kubeconfig"), "token");

        // When
        WorkDirectories.Remove(_parent, runId, NullLogger.Instance);

        // Then
        Assert.IsFalse(System.IO.Directory.Exists(root));
    }

    // Why: terraform links providers out of the shared plugin cache into each workspace; a removal that followed
    // the links would empty the cache every other run is reading from.
    [TestMethod]
    public void RemovingAWorkspace_RemovesItsLinks_NotWhatTheyPointAt()
    {
        // Given
        var cache = System.IO.Directory.CreateDirectory(Path.Combine(_parent, "plugin-cache")).FullName;
        File.WriteAllText(Path.Combine(cache, "provider"), "binary");

        var runId = Guid.NewGuid();
        var root = WorkDirectories.Open(Path.Combine(_parent, "runs"), runId, NullLogger.Instance);
        System.IO.Directory.CreateSymbolicLink(Path.Combine(root, "providers"), cache);
        File.CreateSymbolicLink(Path.Combine(root, "provider-file"), Path.Combine(cache, "provider"));

        // When
        WorkDirectories.Remove(Path.Combine(_parent, "runs"), runId, NullLogger.Instance);

        // Then
        Assert.IsFalse(System.IO.Directory.Exists(root));
        Assert.IsTrue(File.Exists(Path.Combine(cache, "provider")));
    }

    // Why: a worker that died mid-pass never removes its own directory; without a sweep its checkout and secrets
    // stay for the life of the disk, and a sweep that took recent ones would pull a workspace out from under a run.
    [TestMethod]
    public void TheSweep_TakesOnlyWhatIsOlderThanAnyPassCouldBe()
    {
        // Given
        var abandoned = System.IO.Directory.CreateDirectory(Path.Combine(_parent, "abandoned")).FullName;
        var running = System.IO.Directory.CreateDirectory(Path.Combine(_parent, "running")).FullName;
        System.IO.Directory.SetLastWriteTimeUtc(
            abandoned, DateTime.UtcNow - WorkDirectories.Abandoned - TimeSpan.FromMinutes(1));

        // When
        WorkDirectories.Sweep(_parent, WorkDirectories.Abandoned, NullLogger.Instance);

        // Then
        Assert.IsFalse(System.IO.Directory.Exists(abandoned));
        Assert.IsTrue(System.IO.Directory.Exists(running));
    }

    // Why: a retried attempt on the same worker must not build on a stale plan or a half-written values file.
    [TestMethod]
    public void OpeningAgain_StartsEmpty()
    {
        // Given
        var runId = Guid.NewGuid();
        var root = WorkDirectories.Open(_parent, runId, NullLogger.Instance);
        File.WriteAllText(Path.Combine(root, "tfplan"), "stale");

        // When
        var reopened = WorkDirectories.Open(_parent, runId, NullLogger.Instance);

        // Then
        Assert.AreEqual(root, reopened);
        Assert.IsEmpty(System.IO.Directory.EnumerateFileSystemEntries(reopened));
    }
}
