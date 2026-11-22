using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence.Seeding;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// The credentials the installation declares, as each start reconciles them with its configuration — and their
/// secrets, which the broker reads from that configuration and never from the database.
/// </summary>
[TestClass]
public class InstallationCredentialsTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _database = new OrchestratorDatabase();
        _database.Context.Principals.Add(ServiceAccount.CreatePlatform(PlatformPrincipal.Id, PlatformPrincipal.Name));
        _database.Context.Groups.Add(Group.CreateSeeded(
            BuiltInGroups.PlatformGroupId, BuiltInGroups.PlatformGroupName, BuiltInGroups.PlatformGroupDescription,
            createdById: PlatformPrincipal.Id));
        await _database.Context.SaveChangesAsync();
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static InstallationCredentialConfig Token(params string[] gitPrefixes) => new()
    {
        Type = "HttpsToken",
        Username = "x-access-token",
        Url = "https://github.com",
        Secret = "declared-token",
        SourceAccess = gitPrefixes.Length == 0 ? [] : new Dictionary<string, List<string>> { ["Git"] = [.. gitPrefixes] }
    };

    private Task StartAsync(CredentialsConfig config) =>
        InstallationCredentials.ReconcileAsync(_database.NewContext(), config, NullLogger.Instance, CancellationToken.None);

    private async Task<List<Credential>> DeclaredAsync()
    {
        await using var reading = _database.NewContext();
        return await reading.Credentials.Include(credential => credential.SourceAccess)
            .Where(credential => credential.IsDeclared)
            .ToListAsync();
    }

    // Why: the configuration is the only place a declared credential changes, so each start has to apply it — the
    // same row every time, found by its name — and one it no longer declares must not linger as a secret-less credential.
    [TestMethod]
    public async Task EachStart_DeclaresChangesAndRemoves_AsTheConfigurationSays()
    {
        // When — declared
        await StartAsync(new CredentialsConfig { Installation = { ["github"] = Token("https://github.com/acme") } });

        // Then
        var declared = (await DeclaredAsync()).Single();
        Assert.AreEqual(Credential.DeclaredId("github"), declared.Id);
        Assert.AreEqual(BuiltInGroups.PlatformGroupId, declared.OwnerId);
        Assert.IsInstanceOfType<InstallationOrigin>(declared.Origin);
        Assert.IsTrue(declared.SourceAccess.Single().IsCheckPending);

        // When — changed
        await StartAsync(new CredentialsConfig
        {
            Installation = { ["github"] = Token("https://github.com/acme", "https://github.com/acme-labs") }
        });

        // Then
        var changed = (await DeclaredAsync()).Single();
        Assert.AreEqual(declared.Id, changed.Id);
        Assert.HasCount(2, changed.SourceAccess.Single().UrlPrefixes);

        // When — no longer declared
        await StartAsync(new CredentialsConfig());

        // Then
        Assert.IsEmpty(await DeclaredAsync());
    }

    // Why: a credential is one type for its life, so the configuration changing a declared one's type replaces it. Under
    // the same id, so whatever names it still names it; and what it opened is the new declaration's, written for its
    // own transport.
    [TestMethod]
    public async Task ADeclarationOfAnotherType_ReplacesItsCredential_UnderTheSameId()
    {
        // Given
        await StartAsync(new CredentialsConfig { Installation = { ["github"] = Token("https://github.com/acme") } });

        // When
        await StartAsync(new CredentialsConfig
        {
            Installation =
            {
                ["github"] = new InstallationCredentialConfig
                {
                    Type = "SshKey",
                    Host = "github.com",
                    HostKeyFingerprint = "SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU",
                    Secret = "-----BEGIN OPENSSH PRIVATE KEY-----",
                    SourceAccess = new Dictionary<string, List<string>> { ["Git"] = ["git@github.com:acme"] }
                }
            }
        });

        // Then
        var replaced = Assert.IsInstanceOfType<SshKeyCredential>((await DeclaredAsync()).Single());
        Assert.AreEqual(Credential.DeclaredId("github"), replaced.Id);
        Assert.AreEqual("github.com", replaced.Identity.Host);
        Assert.AreSequenceEqual(["ssh://git@github.com/acme"], [.. replaced.SourceAccess.Single().UrlPrefixes]);
    }

    private Credential AddPortalCredential(string name, params string[] gitPrefixes)
    {
        var credential = Credential.Register(
            QualifiedName.In("platform", name), new HttpsTokenIdentity("x-access-token", "https://github.com"),
            new ProtectedSecret("cipher", "purpose", DateTimeOffset.UtcNow), BuiltInGroups.PlatformGroupId, null, PlatformPrincipal.Id);
        credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, gitPrefixes, PlatformPrincipal.Id);
        _database.Context.Credentials.Add(credential);
        return credential;
    }

    // Why: the declaration is the platform's own configuration, and a credential registered before it would otherwise
    // leave it opening nothing, with nothing on its page to say why — so it takes the prefix, and the credential that
    // had it keeps the rest and records where the prefix went.
    [TestMethod]
    public async Task APrefixAPortalCredentialOpens_IsTakenFromIt_AndItsTrailSaysWhere()
    {
        // Given
        var portal = AddPortalCredential("acme", "https://github.com/acme", "https://github.com/other");
        await _database.Context.SaveChangesAsync();

        // When
        await StartAsync(new CredentialsConfig
        {
            Installation = { ["github"] = Token("https://github.com/acme", "https://github.com/acme-labs") }
        });

        // Then
        Assert.AreSequenceEqual(
            ["https://github.com/acme", "https://github.com/acme-labs"],
            [.. (await DeclaredAsync()).Single().SourceAccess.Single().UrlPrefixes]);

        await using var reading = _database.NewContext();
        var yielded = await reading.Credentials.Include(credential => credential.SourceAccess).SingleAsync(credential => credential.Id == portal.Id);
        Assert.AreSequenceEqual(["https://github.com/other"], [.. yielded.SourceAccess.Single().UrlPrefixes]);
        var trail = await reading.AuditLog.Where(entry => entry.EntityId == portal.Id).ToListAsync();
        var entry = trail.SingleOrDefault(entry => entry.EventName == "credential-prefixes-yielded");
        Assert.IsNotNull(entry, string.Join(" | ", trail.Select(row => $"{row.EventName}: {row.Description}")));
        Assert.Contains("the installation declares github", entry.Description!);
    }

    // Why: taking a prefix at start only settles a clash that existed before the declaration; a new one is refused in the
    // Portal, and pointed at the configuration rather than at a credential the Portal cannot change.
    [TestMethod]
    public async Task APortalCredential_CannotOpenADeclaredPrefixAfterwards_AndIsToldWhere()
    {
        // Given
        await StartAsync(new CredentialsConfig { Installation = { ["github"] = Token("https://github.com/acme") } });
        var portal = AddPortalCredential("acme");
        await _database.Context.SaveChangesAsync();
        var handler = new ReplaceCredentialSourceAccessCommandHandler(
            new CredentialRepository(_database.Context), new TestPrincipal(PlatformPrincipal.Id), new TestOwnershipGuard());

        // When
        var open = () => handler.Handle(
            new ReplaceCredentialSourceAccessCommand(portal.Id, "Git", ["https://github.com/acme"]), default).AsTask();

        // Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(open);
        Assert.Contains("as the installation declares", refused.Message);
    }

    // Why: a namespace is how an installation keeps its own naming; the credential is the declaration's however it is
    // named, so the id is the key's and a namespace moved later renames rather than duplicates it.
    [TestMethod]
    public async Task ADeclarationsNamespace_NamesTheCredential_AndMovingItRenamesTheSameOne()
    {
        var token = Token("https://github.com/acme");
        token.Namespace = "source";
        await StartAsync(new CredentialsConfig { Installation = { ["github"] = token } });

        var declared = (await DeclaredAsync()).Single();
        Assert.AreEqual("source/github", declared.Name.ToString());

        await StartAsync(new CredentialsConfig { Installation = { ["github"] = Token("https://github.com/acme") } });

        var renamed = (await DeclaredAsync()).Single();
        Assert.AreEqual(declared.Id, renamed.Id);
        Assert.AreEqual("platform/github", renamed.Name.ToString());
    }

    // Why: unlike a prefix, a name cannot be taken from a Portal credential without renaming it under its owner, so the
    // start says which credential has it and the declaration — or that credential — changes.
    [TestMethod]
    public async Task ANameAPortalCredentialHas_IsRefused_NamingIt()
    {
        AddPortalCredential("github", "https://github.com/acme");
        await _database.Context.SaveChangesAsync();

        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => StartAsync(new CredentialsConfig { Installation = { ["github"] = Token("https://github.com/acme-labs") } }));

        Assert.Contains("already named platform/github", refused.Message);
    }

    // Why: two declared credentials opening one prefix is the configuration contradicting itself; no start could pick
    // one, so it is refused with both names before anything is applied.
    [TestMethod]
    public async Task OnePrefixDeclaredTwice_IsRefused_NamingBoth()
    {
        var start = () => StartAsync(new CredentialsConfig
        {
            Installation = { ["github"] = Token("https://github.com/acme"), ["mirror"] = Token("https://github.com/acme/") }
        });

        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(start);

        Assert.Contains("github", refused.Message);
        Assert.Contains("mirror", refused.Message);
        Assert.IsEmpty(await DeclaredAsync());
    }

    // Why: a declaration the domain refuses — an owner that is no group, a prefix in the wrong form — is a deployment to
    // correct, and the message has to name the key that does it.
    [TestMethod]
    public async Task ADeclarationTheDomainRefuses_FailsTheStart_NamingItsKey()
    {
        var config = new CredentialsConfig { Installation = { ["github"] = Token("https://github.com/acme") } };
        config.Installation["github"].Owner = "nobody";

        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => StartAsync(config));

        Assert.Contains("Credentials:Installation:github", refused.Message);
        Assert.Contains("'nobody' names no group", refused.Message);
    }

    // ── The secret ──

    private sealed class NoProtector : ICredentialProtector
    {
        public ProtectedSecret Protect(CredentialMaterial material) => throw new InvalidOperationException();

        public CredentialMaterial Unprotect(ProtectedSecret secret) =>
            throw new InvalidOperationException("A declared credential's secret is never decrypted from a row.");
    }

    private static CredentialBroker Broker(CredentialsConfig config) =>
        new(new CredentialSecrets(new NoProtector(), new InstallationCredentialSecrets(config)), clients: null!, google: null!, TimeProvider.System);

    // Why: the point of declaring a credential is that its secret lives in the configuration alone; a use is still
    // handed it, from memory, exactly as one registered in the Portal is from its row.
    [TestMethod]
    public async Task TheBroker_HandsOverADeclaredCredentialsSecret_FromTheConfiguration()
    {
        var config = new CredentialsConfig { Installation = { ["github"] = Token("https://github.com/acme") } };
        await StartAsync(config);
        var declared = (await DeclaredAsync()).Single();

        var access = await Broker(config).IssueForSourceAsync(declared, BlueprintArtifactSourceType.Git, "https://github.com/acme/infra");

        Assert.AreEqual("declared-token", Assert.IsInstanceOfType<TokenAccess>(access).Token);
    }

    [TestMethod]
    public async Task TheBroker_RefusesADeclaredCredentialTheConfigurationHoldsNoSecretFor()
    {
        await StartAsync(new CredentialsConfig { Installation = { ["github"] = Token("https://github.com/acme") } });
        var declared = (await DeclaredAsync()).Single();

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(
            () => Broker(new CredentialsConfig()).IssueForSourceAsync(declared, BlueprintArtifactSourceType.Git, "https://github.com/acme/infra"));

        Assert.AreEqual(VerificationStatus.Misconfigured, refused.Status);
        Assert.Contains("credential-github-secret", refused.Message);
    }

    // Why: the directory is read with the one credential the contract names (ADR010); marking it on each start is what
    // the broker and the sync ask, and its page shows how the reads go. Named elsewhere, the use must move with it.
    [TestMethod]
    public async Task TheDirectorysCredential_IsMarkedAsReadingIt_UntilTheContractNamesAnother()
    {
        // Given
        var reader = new InstallationCredentialConfig
        {
            Type = "GitLabToken",
            Url = "https://gitlab.example.test",
            Secret = "glpat-directory",
            Directory = true
        };

        // When
        await StartAsync(new CredentialsConfig { Installation = { ["gitlab"] = reader } });

        // Then
        var declared = (await ReadWithDirectoryAsync()).Single();
        Assert.IsTrue(declared.Allows(CredentialPurpose.Directory));
        Assert.IsTrue(declared.Directory!.IsCheckPending);

        // When — no longer named
        reader.Directory = false;
        await StartAsync(new CredentialsConfig { Installation = { ["gitlab"] = reader } });

        // Then
        Assert.IsNull((await ReadWithDirectoryAsync()).Single().Directory);
    }

    [TestMethod]
    public async Task AnEntraApp_IsDeclaredWithItsTenant()
    {
        await StartAsync(new CredentialsConfig
        {
            Installation =
            {
                ["entra"] = new InstallationCredentialConfig
                {
                    Type = "EntraApp", AppId = "client", TenantId = "contoso", Secret = "client-secret", Directory = true
                }
            }
        });

        var declared = (await ReadWithDirectoryAsync()).Single();
        Assert.AreEqual(new EntraAppIdentity("contoso", "client"), declared.Identity);
        Assert.IsInstanceOfType<InstallationOrigin>(declared.Origin);
    }

    // Why: the bot's app and tenant are what every post names, read back through the identity's own constructor; and
    // marked as posting, it is what offers Teams.
    [TestMethod]
    public async Task ATeamsBot_IsDeclaredWithItsAppAndTenant_AsPostingNotifications()
    {
        await StartAsync(new CredentialsConfig
        {
            Installation =
            {
                ["teams"] = new InstallationCredentialConfig
                {
                    Type = "TeamsBot", AppId = "8F2C6B1E-3D4A-4F5B-9C7D-1E2F3A4B5C6D",
                    TenantId = "72f988bf-86f1-41af-91ab-2d7cd011db47", Secret = "client-secret", Notifications = true
                }
            }
        });

        var declared = (await ReadWithDirectoryAsync()).Single();
        Assert.AreEqual(
            new TeamsBotIdentity("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", "72f988bf-86f1-41af-91ab-2d7cd011db47"),
            declared.Identity);
        Assert.IsTrue(declared.Allows(CredentialPurpose.Notifications));
        Assert.IsInstanceOfType<InstallationOrigin>(declared.Origin);
    }

    // ── For execution targets ──

    private static InstallationCredentialConfig Role() => new()
    {
        Type = "AwsRole",
        RoleArn = "arn:aws:iam::123456789012:role/lembos-deployer",
        ExternalId = "lembos"
    };

    private async Task<ExecutionTarget> NameFromATargetAsync(Guid credentialId)
    {
        await using var writing = _database.NewContext();
        var credential = await writing.Credentials.SingleAsync(each => each.Id == credentialId);
        var target = ExecutionTarget.Register(
            QualifiedName.In("platform", "aws-prod"),
            new AwsAccountConnection("000000000001"),
            credential, [BuiltInGroups.PlatformGroupId],
            BuiltInGroups.PlatformGroupId, null, null, stateStore: null, PlatformPrincipal.Id);
        target.RecordVerification(VerificationStatus.Reachable, null, DateTimeOffset.UtcNow);
        writing.ExecutionTargets.Add(target);
        await writing.SaveChangesAsync();
        return target;
    }

    // Why: a role is let in by its trust policy, so the contract asks for no secret — and the start must not refuse
    // one for lacking what it never has.
    [TestMethod]
    public async Task ARole_IsDeclaredWithItsArnAndNoSecret()
    {
        await StartAsync(new CredentialsConfig { Installation = { ["aws"] = Role() } });

        var declared = (await DeclaredAsync()).Single();
        Assert.AreEqual(CredentialType.AwsRole, declared.Type);
        Assert.AreEqual(new AwsRoleIdentity("arn:aws:iam::123456789012:role/lembos-deployer", "lembos"), declared.Identity);
        Assert.AreEqual(CredentialMethod.AwsAssumeRole, declared.TargetMethod);
    }

    // Why: a platform team declares its Azure, Google and Cloudflare credentials as it declares an AWS role. Each type's
    // fields must reach the domain, and a type that holds no secret must start without one.
    [TestMethod]
    public async Task TheAzureGoogleAndCloudflareTypes_AreDeclaredWithTheirFields()
    {
        // Given
        const string tenant = "8d1f3a52-7c4e-4b8a-9f0e-2c6d5e4b3a21";
        const string client = "3b2a1c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d";
        const string account = "deployer@acme.iam.gserviceaccount.com";
        const string cloudflare = "023e105f4ecef8ad9ca31a8372d0c353";
        var config = new CredentialsConfig
        {
            Installation =
            {
                ["azure-principal"] = new() { Type = "AzureServicePrincipal", TenantId = tenant, AppId = client, Secret = "s" },
                ["azure-ambient"] = new() { Type = "AzureAmbient", AppId = client },
                ["gcp-key"] = new() { Type = "GcpServiceAccountKey", ServiceAccount = account, Secret = "{}" },
                ["gcp-impersonation"] = new() { Type = "GcpImpersonation", ServiceAccount = account },
                ["gcp-ambient"] = new() { Type = "GcpAmbient" },
                ["cloudflare"] = new() { Type = "CloudflareApiToken", AccountId = cloudflare, Secret = "t" }
            }
        };

        // When
        Assert.IsEmpty(config.Validate());
        await StartAsync(config);

        // Then
        var declared = (await DeclaredAsync()).ToDictionary(credential => credential.Name.Name, credential => credential.Identity);
        Assert.AreEqual(
            CredentialIdentity.For(CredentialType.AzureServicePrincipal, appId: client, tenantId: tenant),
            declared["azure-principal"]);
        Assert.AreEqual(CredentialIdentity.For(CredentialType.AzureAmbient, appId: client), declared["azure-ambient"]);
        Assert.AreEqual(
            CredentialIdentity.For(CredentialType.GcpServiceAccountKey, serviceAccount: account), declared["gcp-key"]);
        Assert.AreEqual(
            CredentialIdentity.For(CredentialType.GcpImpersonation, serviceAccount: account), declared["gcp-impersonation"]);
        Assert.AreEqual(CredentialIdentity.For(CredentialType.GcpAmbient), declared["gcp-ambient"]);
        Assert.AreEqual(CredentialIdentity.For(CredentialType.CloudflareApiToken, accountId: cloudflare), declared["cloudflare"]);
    }

    // Why: its secret is in the configuration, so a rotation there is noticed only by presenting it — every start
    // asks the targets that name it to do that.
    [TestMethod]
    public async Task EachStart_AsksTheTargetsNamingADeclaredCredentialToBeChecked()
    {
        await StartAsync(new CredentialsConfig { Installation = { ["aws"] = Role() } });
        var target = await NameFromATargetAsync(Credential.DeclaredId("aws"));

        await StartAsync(new CredentialsConfig { Installation = { ["aws"] = Role() } });

        await using var reading = _database.NewContext();
        Assert.IsNotNull((await reading.ExecutionTargets.SingleAsync(each => each.Id == target.Id)).CheckRequestedAt);
    }

    // Why: removed, nothing would authenticate the target; the Portal refuses the same removal, so the start does too
    // rather than leaving the target to be refused at its next run.
    [TestMethod]
    public async Task NoLongerDeclaringACredentialATargetNames_FailsTheStart_NamingTheTarget()
    {
        await StartAsync(new CredentialsConfig { Installation = { ["aws"] = Role() } });
        await NameFromATargetAsync(Credential.DeclaredId("aws"));

        var start = () => StartAsync(new CredentialsConfig());

        var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(start);
        Assert.Contains("platform/aws-prod", refusal.Message);
    }

    [TestMethod]
    public async Task RedeclaringACredentialAsATypeItsTargetsCannotUse_FailsTheStart()
    {
        await StartAsync(new CredentialsConfig { Installation = { ["aws"] = Role() } });
        await NameFromATargetAsync(Credential.DeclaredId("aws"));

        var start = () => StartAsync(new CredentialsConfig
        {
            Installation =
            {
                ["aws"] = new InstallationCredentialConfig
                {
                    Type = "KubeToken", ServerUrl = "https://k8s.example.test:6443", Secret = "token"
                }
            }
        });

        var refusal = await Assert.ThrowsExactlyAsync<InvalidOperationException>(start);
        Assert.Contains("Give the target another credential first", refusal.Message);
    }

    private async Task<List<Credential>> ReadWithDirectoryAsync()
    {
        await using var reading = _database.NewContext();
        return await reading.Credentials.Include(credential => credential.Directory)
            .Where(credential => credential.IsDeclared)
            .ToListAsync();
    }
}
