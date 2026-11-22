using Lembos.Core.Authorization;
using Lembos.Identity.Client;
using Lembos.Platform.Worker.Hosting.Authentication;
using Lembos.Platform.Worker.Workflows.Checks;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Tests.Workflows.Checks;

/// <summary>Which account a credential check reads the directory as.</summary>
[TestClass]
public sealed class DirectoryCheckIdentityTests
{
    // Why: a check runs as the Execution Agent, whose role holds no directory token. Its read asked the broker as that
    // account and was refused, so a credential the sync read with in the same minute showed as Unauthorized (found in
    // the AKS install test of 1.0.0-rc.1).
    [TestMethod]
    public async Task TheCheck_ReadsTheDirectoryAsTheDirectorySynchronizer()
    {
        // Given
        var source = new RecordingSource();
        await using var services = Services(source, withReaderKey: true);

        // When
        BuiltInServiceAccount? readAs;
        using (ServiceAccountScope.Enter(BuiltInServiceAccounts.ExecutionAgent))
        {
            var (result, rosterSize) = await ConnectionCheckActivities.ProbeDirectoryAsync(services, CancellationToken.None);
            Assert.AreEqual(VerificationStatus.Reachable, result.Status);
            Assert.AreEqual(1, rosterSize);
            readAs = source.ReadAs;
        }

        // Then
        Assert.AreEqual(BuiltInServiceAccounts.DirectorySynchronizer.ClientId, readAs?.ClientId);
        Assert.IsNull(ServiceAccountScope.Account, "the check's own scope is left as it was");
    }

    // Why: a worker split so that it runs checks but not the sync holds no key for the reader. Said, rather than read
    // as the Execution Agent and reported as a refusal by the directory's provider.
    [TestMethod]
    public async Task AWorkerWithoutTheReadersKey_SaysSo_AndReadsNothing()
    {
        var source = new RecordingSource();
        await using var services = Services(source, withReaderKey: false);

        var (result, _) = await ConnectionCheckActivities.ProbeDirectoryAsync(services, CancellationToken.None);

        Assert.AreEqual(VerificationStatus.Misconfigured, result.Status);
        Assert.IsFalse(source.Read);
    }

    private static ServiceProvider Services(IDirectorySource source, bool withReaderKey)
    {
        var services = new ServiceCollection();
        services.AddSingleton(source);

        if (withReaderKey)
        {
            var reader = BuiltInServiceAccounts.DirectorySynchronizer.ClientId;
            services.AddKeyedSingleton(reader, new ServiceAccountTokenSource(
                ClientCredential.Secret(reader, "unused"), [], () => throw new InvalidOperationException("No token is fetched here."),
                NullLogger<ServiceAccountTokenSource>.Instance));
        }

        return services.BuildServiceProvider();
    }

    private sealed class RecordingSource : IDirectorySource
    {
        public string Name => "Entra";

        public bool Read { get; private set; }

        public BuiltInServiceAccount? ReadAs { get; private set; }

        public Task<IReadOnlyList<DirectoryMember>> ListMembersAsync(CancellationToken cancellationToken = default)
        {
            Read = true;
            ReadAs = ServiceAccountScope.Account;
            return Task.FromResult<IReadOnlyList<DirectoryMember>>([null!]);
        }
    }
}
