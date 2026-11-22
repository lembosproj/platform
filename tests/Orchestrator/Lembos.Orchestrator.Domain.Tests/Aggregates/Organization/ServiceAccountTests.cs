using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

[TestClass]
public class ServiceAccountTests
{
    private static ServiceAccount CreateAccount() => new("Execution Agent", createdById: Guid.NewGuid());

    /// <summary>One of the platform's own, under its reserved id — the only thing that makes an account declared.</summary>
    private static ServiceAccount CreateDeclared() =>
        new(BuiltInServiceAccounts.ExecutionAgent.Name, createdById: Guid.NewGuid(),
            id: BuiltInServiceAccounts.ExecutionAgent.Id, clientId: BuiltInServiceAccounts.ExecutionAgent.ClientId);

    private static ServiceAccountKey RsaKey(DateTimeOffset? addedAt = null, int bits = 2048)
    {
        using var rsa = RSA.Create(bits);
        return ServiceAccountKey.Parse(rsa.ExportSubjectPublicKeyInfoPem(), addedAt ?? DateTimeOffset.UtcNow);
    }

    private static ServiceAccount CreateOwned(ServiceAccountKey? key = null, Guid? owner = null) =>
        ServiceAccount.CreateOwned(
            "GitHub Actions", "github-actions-ab12cd", owner ?? Guid.NewGuid(), key ?? RsaKey(), createdById: Guid.NewGuid());

    private static Role MachineOnlyRole()
    {
        var executor = BuiltInRoles.Executor;
        return Role.CreateSeeded(executor.Id, executor.Name, executor.Description, executor.Permissions);
    }

    // Why: the machine-only rule is a refusal for people, not for the platform's own machines. Were it applied
    // to declared accounts too, the Execution Agent could not hold the role that lets it reach a cloud account.
    [TestMethod]
    public void AssignRole_WhenRoleGrantsAMachineOnlyPermission_Succeeds()
    {
        // Given
        var account = CreateDeclared();
        account.ClearDomainEvents();
        var role = MachineOnlyRole();

        // When
        account.AssignRole(role, assignedById: null);

        // Then
        Assert.IsTrue(role.IsMachineOnly);
        Assert.HasCount(1, account.Roles);
        Assert.HasCount(1, account.DomainEvents!.OfType<ServiceAccountRoleAssignedDomainEvent>());
    }

    // Why: whoever holds a team's machine's private key holds its roles. A machine-only permission marks an act
    // a person doing would be a defect, and a CI system is operated by people — so a usable cloud credential
    // must not be reachable through a key a team keeps in its pipeline settings.
    [TestMethod]
    public void AssignRole_OnAnOwnedAccount_RefusesAMachineOnlyRole()
    {
        // Given
        var account = CreateOwned();
        account.ClearDomainEvents();

        // When
        var assign = () => account.AssignRole(MachineOnlyRole(), assignedById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(assign);
        Assert.IsEmpty(account.Roles);
    }





    // Why: the seeder recreates a declared account Active on the next start, so archiving one would leave the
    // two services disagreeing about whether it may act until then.
    [TestMethod]
    public void Archive_OnADeclaredAccount_Throws()
    {
        // Given
        var account = CreateDeclared();

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => account.Archive(modifiedById: null));
    }


    // ── Keys ──

    // Why: the id a token request names its key by has to be the same on both sides, and it has to be the
    // key's own — two uploads of one key must be one key. RFC 7638 is the one definition of that.
    [TestMethod]
    public void ServiceAccountKey_Parse_ReadsRsaAndEcdsaPublicKeys_AndDerivesTheirIds()
    {
        // Given
        using var rsa = RSA.Create(2048);
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var at = DateTimeOffset.UtcNow;

        // When
        var rsaKey = ServiceAccountKey.Parse(rsa.ExportSubjectPublicKeyInfoPem(), at);
        var again = ServiceAccountKey.Parse("\n" + rsa.ExportSubjectPublicKeyInfoPem() + "\n", at.AddDays(1));
        var ecKey = ServiceAccountKey.Parse(ecdsa.ExportSubjectPublicKeyInfoPem(), at);

        // Then
        Assert.AreEqual("RS256", rsaKey.Algorithm);
        Assert.AreEqual("ES256", ecKey.Algorithm);
        Assert.AreEqual(rsaKey.KeyId, again.KeyId);
        Assert.AreEqual(rsaKey, again);
        Assert.AreNotEqual(rsaKey.KeyId, ecKey.KeyId);
        Assert.DoesNotContain("PRIVATE", rsaKey.PublicKeyPem);
    }

    // Why: a private key that reached the platform is a private key to replace, and extracting its public
    // half would hide that. A short RSA key is one an assertion should not be trusted from.
    [TestMethod]
    public void ServiceAccountKey_Parse_RefusesPrivateKeysAndShortKeys()
    {
        // Given
        using var rsa = RSA.Create(2048);
        using var small = RSA.Create(1024);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(
            () => ServiceAccountKey.Parse(rsa.ExportPkcs8PrivateKeyPem(), DateTimeOffset.UtcNow));
        Assert.ThrowsExactly<OrchestratorDomainException>(
            () => ServiceAccountKey.Parse(small.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow));
        Assert.ThrowsExactly<OrchestratorDomainException>(
            () => ServiceAccountKey.Parse("not a key", DateTimeOffset.UtcNow));
    }

    [TestMethod]
    public void CreateOwned_ReachesItsOwnersSubtree_AndAwaitsIdentityForItsKey()
    {
        // Given
        var owner = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var key = RsaKey(at);

        // When
        var account = CreateOwned(key, owner);

        // Then
        Assert.IsFalse(account.IsDeclared);
        Assert.AreEqual(owner, account.OwnerGroupId);
        Assert.AreSequenceEqual([owner], [.. account.ScopeGroupIds]);
        Assert.IsFalse(account.ReachesWholeOrganization);
        Assert.IsFalse(account.RequiresDelegation);
        Assert.AreSequenceEqual([key], [.. account.Keys]);
        Assert.AreEqual(at, account.CredentialIssuedAt);
        Assert.IsTrue(account.AwaitsProvisioning);
        Assert.HasCount(1, account.DomainEvents!.OfType<ServiceAccountCreatedDomainEvent>());
    }

    // Why: nothing is held to forget, so "confirmed" has to be decided from the stamps — and a key added
    // after the sync read must leave the account pending for the next one.
    [TestMethod]
    public void ConfirmProvisioned_ClearsPendingOnlyForTheCurrentKeySet()
    {
        // Given
        var first = DateTimeOffset.UtcNow;
        var account = CreateOwned(RsaKey(first));
        account.AddKey(RsaKey(first.AddMinutes(1)), modifiedById: null);
        account.ClearDomainEvents();

        // When — the sync read the set before the second key was added
        account.ConfirmProvisioned(first, at: first.AddMinutes(2));

        // Then
        Assert.IsTrue(account.AwaitsProvisioning);
        Assert.IsEmpty(account.DomainEvents!);

        // When — the next sync carried both
        account.ConfirmProvisioned(first.AddMinutes(1), at: first.AddMinutes(3));

        // Then
        Assert.IsFalse(account.AwaitsProvisioning);
        Assert.HasCount(1, account.DomainEvents!.OfType<ServiceAccountProvisionedDomainEvent>());
    }

    // Why: an active account with no key could obtain nothing and would look, on every page, like one that
    // can. Rotation is add-then-remove, so the last key goes only once there is another — or the account is
    // out of service anyway.
    // Why: a declared account's key is configuration Identity reads at start. Minting one here would hand
    // over a key the token endpoint has never heard of, and the next restart would not fix it.
    [TestMethod]
    public void AddKey_OnADeclaredAccount_Throws()
    {
        // Given
        var account = CreateDeclared();

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => account.AddKey(RsaKey(), modifiedById: null));
        Assert.IsEmpty(account.Keys);
    }

    [TestMethod]
    public void AddKey_OnAnArchivedAccount_Throws()
    {
        // Given
        var account = CreateOwned();
        account.Archive(modifiedById: null);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => account.AddKey(RsaKey(), modifiedById: null));
    }

    // Why: the same key twice would be two rows an assertion's kid resolves to, and a removal that took one
    // would leave the other verifying.
    [TestMethod]
    public void AddKey_RefusesAKeyAlreadyHeld()
    {
        // Given
        var account = CreateOwned();

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(
            () => account.AddKey(account.Keys.Single(), modifiedById: null));
    }

    [TestMethod]
    public void RemoveKey_RefusesTheLastKeyOfAnAccountInService()
    {
        // Given
        var only = RsaKey();
        var account = CreateOwned(only);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => account.RemoveKey(only.KeyId, null, DateTimeOffset.UtcNow));

        var next = RsaKey();
        account.AddKey(next, modifiedById: null);
        account.RemoveKey(only.KeyId, null, DateTimeOffset.UtcNow);
        Assert.AreSequenceEqual([next], [.. account.Keys]);

        account.Archive(modifiedById: null);
        account.RemoveKey(next.KeyId, null, DateTimeOffset.UtcNow);
        Assert.IsEmpty(account.Keys);
    }


    [TestMethod]
    public void RevokeOrganizationReach_WhenGranted_NarrowsAndKeepsTheSubtreeGrants()
    {
        // Given
        var group = Guid.NewGuid();
        var account = new ServiceAccount(
            "Execution Agent", createdById: Guid.NewGuid(), scopeGroupIds: [group], reachesWholeOrganization: true);
        account.ClearDomainEvents();

        // When
        account.RevokeOrganizationReach(modifiedById: null);

        // Then
        Assert.IsFalse(account.ReachesWholeOrganization);
        Assert.Contains(group, account.ScopeGroupIds);
        Assert.HasCount(1, account.DomainEvents!.OfType<ServiceAccountOrganizationReachRevokedDomainEvent>());
    }

    [TestMethod]
    public void GrantOrganizationReach_WhenNotGranted_ReachesEverything()
    {
        // Given
        var account = CreateAccount();
        account.ClearDomainEvents();

        // When
        account.GrantOrganizationReach(modifiedById: null);

        // Then
        Assert.IsTrue(account.ReachesWholeOrganization);
        Assert.HasCount(1, account.DomainEvents!.OfType<ServiceAccountOrganizationReachGrantedDomainEvent>());
    }

    // Why: the commands are called again on redelivery and by a double-click; a repeat must neither add an
    // audit entry nor bump the concurrency token another writer is holding.
    [TestMethod]
    public void GrantOrganizationReach_WhenAlreadyGranted_IsANoOp()
    {
        // Given
        var account = new ServiceAccount("Drift Reconciler", createdById: Guid.NewGuid(), reachesWholeOrganization: true);
        account.ClearDomainEvents();
        var token = account.ConcurrencyToken;

        // When
        account.GrantOrganizationReach(modifiedById: null);

        // Then
        Assert.IsEmpty(account.DomainEvents!);
        Assert.AreEqual(token, account.ConcurrencyToken);
    }

    [TestMethod]
    public void GrantScope_WhenGranted_RecordsTheSubtree()
    {
        // Given
        var account = CreateAccount();
        account.ClearDomainEvents();
        var group = Guid.NewGuid();

        // When
        account.GrantScope(group, modifiedById: null);
        account.GrantScope(group, modifiedById: null);

        // Then
        Assert.HasCount(1, account.ScopeGroupIds);
        Assert.HasCount(1, account.DomainEvents!.OfType<ServiceAccountScopeGrantedDomainEvent>());
    }

    // Why: the platform principal's reach is the bypass. A revocation that appeared to succeed while it went
    // on reaching everything would tell an operator the estate was narrowed when it was not.
    [TestMethod]
    public void RevokeOrganizationReach_OnThePlatformPrincipal_Throws()
    {
        // Given
        var platform = ServiceAccount.CreatePlatform(Guid.NewGuid(), "Lembos Platform");

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => platform.RevokeOrganizationReach(modifiedById: null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => platform.GrantScope(Guid.NewGuid(), modifiedById: null));
    }
}
