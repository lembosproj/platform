using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.ReadStores.Organization;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>
/// A team's machine, from the command that mints its key pair to the read that carries the public half to Identity.
/// </summary>
[TestClass]
public class ServiceAccountOwnershipTests
{
    public TestContext TestContext { get; set; } = null!;

    private OrchestratorDatabase _database = null!;
    private Guid _actorId;
    private Guid _ownerId;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _actorId = actor.Id;
        _ownerId = owner.Id;
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<ServiceAccountCredential> CreateAsync(
        IReadOnlyList<Guid>? roleIds = null, Guid? ownerId = null, string? publicKey = null)
    {
        await using var writing = _database.NewContext();

        var credential = await new CreateServiceAccountCommandHandler(
                new ServiceAccountRepository(writing), new GroupRepository(writing), new RoleRepository(writing),
                new TestPrincipal(_actorId), TimeProvider.System)
            .Handle(new CreateServiceAccountCommand("GitHub Actions", ownerId ?? _ownerId, "CI", roleIds, publicKey),
                TestContext.CancellationToken);

        await writing.SaveChangesAsync(TestContext.CancellationToken);
        return credential;
    }

    private static string PublicKeyPem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportSubjectPublicKeyInfoPem();
    }

    private async Task<ServiceAccountSyncModel?> ReadForSyncAsync(Guid id)
    {
        await using var reading = _database.NewContext();

        return await new GetServiceAccountForSyncQueryHandler(new ServiceAccountReadStore(reading))
            .Handle(new GetServiceAccountForSyncQuery(id), TestContext.CancellationToken);
    }

    private async Task<ServiceAccount> RereadAsync(Guid id)
    {
        await using var reading = _database.NewContext();
        return await reading.Principals.AsNoTracking().OfType<ServiceAccount>()
            .SingleAsync(account => account.Id == id, TestContext.CancellationToken);
    }



    // Why: a declared account is Identity's seeder's to reconcile. A sync that read one would push roles and a
    // status onto an account whose declaration says otherwise, and the next start would push them back.
    [TestMethod]
    public async Task GetServiceAccountForSync_AnswersNothingForADeclaredAccount()
    {
        // Given
        var declared = BuiltInServiceAccounts.ExecutionAgent;
        _database.Context.Principals.Add(new ServiceAccount(
            declared.Name, createdById: _actorId, id: declared.Id, clientId: declared.ClientId));
        await _database.Context.SaveChangesAsync(TestContext.CancellationToken);

        // Then
        Assert.IsNull(await ReadForSyncAsync(declared.Id));
    }

    // Why: the refusal has to hold from the command, not only in the aggregate — and it has to hold at creation,
    // where the role list rides along with everything else.
    [TestMethod]
    public async Task CreateServiceAccount_WithAMachineOnlyRole_IsRefused()
    {
        // Given
        var executor = BuiltInRoles.Executor;
        _database.Context.Roles.Add(Role.CreateSeeded(executor.Id, executor.Name, executor.Description, executor.Permissions));
        await _database.Context.SaveChangesAsync(TestContext.CancellationToken);

        // When
        var create = async () => await CreateAsync([executor.Id]);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(create);
    }

    // Why: the other bargain. A team that generated its own pair is handed nothing, because nothing of theirs
    // was ever here; what the sync reads is the public key under the id the assertion will name, and the
    // confirmation settles what the page shows as pending.
    [TestMethod]
    public async Task CreateServiceAccount_WithATeamsOwnKey_HandsBackNothing_AndCarriesThePublicKey()
    {
        // Given
        var pem = PublicKeyPem();

        // When
        var credential = await CreateAsync(publicKey: pem);

        // Then
        Assert.IsNull(credential.PrivateKey);

        var stored = await RereadAsync(credential.Id);
        Assert.HasCount(1, stored.Keys);
        Assert.AreEqual(credential.KeyId, stored.Keys.Single().KeyId);
        Assert.IsTrue(stored.AwaitsProvisioning);

        var carried = await ReadForSyncAsync(credential.Id);
        Assert.IsNotNull(carried);
        Assert.IsTrue(carried.AwaitsProvisioning);
        Assert.AreEqual(stored.Keys.Single().KeyId, carried.Keys.Single().KeyId);
        Assert.AreEqual(stored.Keys.Single().PublicKeyPem, carried.Keys.Single().PublicKey);
        Assert.AreEqual(stored.CredentialIssuedAt, carried.CredentialIssuedAt);

        // When — Identity confirms the set it was carried
        await using (var writing = _database.NewContext())
        {
            await new ConfirmServiceAccountProvisionedCommandHandler(new ServiceAccountRepository(writing), TimeProvider.System)
                .Handle(new ConfirmServiceAccountProvisionedCommand(credential.Id, carried.CredentialIssuedAt!.Value), TestContext.CancellationToken);
            await writing.SaveChangesAsync(TestContext.CancellationToken);
        }

        // Then
        Assert.IsFalse((await RereadAsync(credential.Id)).AwaitsProvisioning);
        Assert.IsNull((await ReadForSyncAsync(credential.Id))!.CredentialIssuedAt);
    }

    // Why: the download bargain. The private key in the reply has to be the pair of the public key the
    // account holds — under the id the page names the file by — and nothing of it may stay behind.
    [TestMethod]
    public async Task CreateServiceAccount_MintsThePair_AndHandsBackThePrivateHalfOnce()
    {
        // When
        var credential = await CreateAsync();

        // Then
        Assert.IsNotNull(credential.PrivateKey);
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----", credential.PrivateKey);

        var stored = await RereadAsync(credential.Id);
        var held = stored.Keys.Single();
        Assert.AreEqual(credential.KeyId, held.KeyId);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(credential.PrivateKey);
        Assert.AreEqual(held.KeyId, ServiceAccountKey.Parse(rsa.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow).KeyId);
        Assert.DoesNotContain("PRIVATE", held.PublicKeyPem);
    }

    // Why: rotation with overlap. The new key is handed over while the old one still verifies, so the
    // system can switch before anything is removed.
    [TestMethod]
    public async Task GenerateServiceAccountKey_AddsAKey_AndKeepsTheOthers()
    {
        // Given
        var created = await CreateAsync();

        // When
        ServiceAccountCredential generated;
        await using (var writing = _database.NewContext())
        {
            generated = await new GenerateServiceAccountKeyCommandHandler(
                    new ServiceAccountRepository(writing), new TestPrincipal(_actorId), TimeProvider.System)
                .Handle(new GenerateServiceAccountKeyCommand(created.Id), TestContext.CancellationToken);
            await writing.SaveChangesAsync(TestContext.CancellationToken);
        }

        // Then
        Assert.IsNotNull(generated.PrivateKey);
        Assert.AreNotEqual(created.KeyId, generated.KeyId);

        var stored = await RereadAsync(created.Id);
        Assert.AreSequenceEqual([created.KeyId!, generated.KeyId!], [.. stored.Keys.Select(key => key.KeyId)]);
        Assert.IsTrue(stored.AwaitsProvisioning);
    }


    [TestMethod]
    public async Task CreateServiceAccount_ForAGroupThatDoesNotExist_IsRefused()
    {
        // When
        var create = async () => await CreateAsync(ownerId: Guid.CreateVersion7());

        // Then
        await Assert.ThrowsExactlyAsync<NotFoundException>(create);
    }

}
