using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>
/// The Directory Synchronizer's own records of a person — a first sign-in, a departure — which do what an
/// administrator's Activate and Archive do, under the synchronizer's internal permission (ADR006).
/// </summary>
[TestClass]
public class DirectoryPeopleTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Guid SynchronizerId, Guid PersonId)> SeedAsync()
    {
        var (synchronizer, _) = TestData.SeedPrincipals(_database.Context, "-sync");
        var person = new User("Grace Hopper", "grace@example.test");
        _database.Context.Users.Add(person);
        await _database.Context.SaveChangesAsync();
        return (synchronizer.Id, person.Id);
    }

    private async Task SendAsync(Guid actorId, RecordFirstSignInCommand command)
    {
        await using var writing = _database.NewContext();
        await new RecordFirstSignInCommandHandler(new UserRepository(writing), new TestPrincipal(actorId))
            .Handle(command, CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task SendAsync(Guid actorId, RecordDirectoryDepartureCommand command)
    {
        await using var writing = _database.NewContext();
        await new RecordDirectoryDepartureCommandHandler(new UserRepository(writing), new TestPrincipal(actorId))
            .Handle(command, CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task<PrincipalStatus> StatusAsync(Guid personId)
    {
        await using var reading = _database.NewContext();
        return (await reading.Users.SingleAsync(user => user.Id == personId)).Status;
    }

    // Why: an invited person's first sign-in is what makes them active; recorded nowhere, they would stay invited.
    [TestMethod]
    public async Task AFirstSignIn_MakesAnInvitedPersonActive()
    {
        // Given
        var (synchronizerId, personId) = await SeedAsync();

        // When
        await SendAsync(synchronizerId, new RecordFirstSignInCommand(personId));

        // Then
        Assert.AreEqual(PrincipalStatus.Active, await StatusAsync(personId));
    }

    // Why: the activity that records it is retried by Temporal. A redelivery finding the person already active must
    // be answered, not refused — a refusal would fail an activity whose work was done.
    [TestMethod]
    public async Task AFirstSignIn_RecordedTwice_IsAnsweredTheSecondTime()
    {
        // Given
        var (synchronizerId, personId) = await SeedAsync();
        await SendAsync(synchronizerId, new RecordFirstSignInCommand(personId));

        // When
        await SendAsync(synchronizerId, new RecordFirstSignInCommand(personId));

        // Then
        Assert.AreEqual(PrincipalStatus.Active, await StatusAsync(personId));
    }

    // Why: somebody the directory no longer names must lose the platform, or a leaver keeps what they held.
    [TestMethod]
    public async Task ADeparture_ArchivesThePerson_AndIsAnsweredWhenRecordedAgain()
    {
        // Given
        var (synchronizerId, personId) = await SeedAsync();

        // When
        await SendAsync(synchronizerId, new RecordDirectoryDepartureCommand(personId));
        await SendAsync(synchronizerId, new RecordDirectoryDepartureCommand(personId));

        // Then
        Assert.AreEqual(PrincipalStatus.Archived, await StatusAsync(personId));
    }
}
