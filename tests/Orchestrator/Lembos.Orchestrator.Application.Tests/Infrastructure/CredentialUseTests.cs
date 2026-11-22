using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// The two ways a credential's secret leaves the Orchestrator for source access: issued for a version a run or a check
/// fetches, and issued to check the credential itself. Both are asked for by purpose, both decide here — not in the
/// caller — which credential and which address the secret goes to, and both leave an audit row on the credential.
/// </summary>
[TestClass]
public class CredentialUseTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>Reversible and visibly fake, so a test can tell which credential's secret came back.</summary>
    private sealed class PlainProtector : ICredentialProtector
    {
        public ProtectedSecret Protect(CredentialMaterial material) =>
            new($"protected:{material.Token}", ICredentialProtector.Purpose, DateTimeOffset.UtcNow);

        public CredentialMaterial Unprotect(ProtectedSecret secret) =>
            new(Token: secret.Ciphertext["protected:".Length..]);
    }

    private static readonly PlainProtector Protector = new();

    // A token passes through the broker as itself, so no client is ever asked for.
    // The installation's one declared credential below, the directory's, with its secret where a deployment keeps it.
    private static CredentialBroker Broker() =>
        new(new CredentialSecrets(
                Protector,
                new InstallationCredentialSecrets(new CredentialsConfig
                {
                    Installation =
                    {
                        ["okta"] = new InstallationCredentialConfig { Type = "OktaToken", Url = "https://acme.okta.com", Secret = "okta-token" },
                        ["slack"] = new InstallationCredentialConfig { Type = "SlackApp", Notifications = true, Secret = "xoxb-test" },
                        ["mail"] = new InstallationCredentialConfig
                        {
                            Type = "SmtpRelay", Url = "smtp://mail.acme.com:587", Username = "lembos", Mail = true, Secret = "relay-password"
                        }
                    }
                })),
            clients: null!,
            google: null!,
            TimeProvider.System);

    private async Task<(Guid ActorId, Guid OwnerId, BlueprintVersion Version)> SeedVersionAsync(string location)
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id);
        var version = blueprint.PublishNewVersion(
            "1.0.0",
            new GitSource(location, "v1.0.0"),
            null, null, null, null, null, actor.Id);

        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();
        return (actor.Id, owner.Id, version);
    }

    private Credential Add(string? prefix, Guid ownerId, string secret, string name)
    {
        var credential = Credential.Register(
            QualifiedName.In("platform", name), new HttpsTokenIdentity("x-access-token", "https://github.com"),
            Protector.Protect(new CredentialMaterial(Token: secret)), ownerId, null, null);

        if (prefix is not null)
            credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, [prefix], null);

        _database.Context.Credentials.Add(credential);
        return credential;
    }

    private IssueSourceCredentialCommandHandler IssueSource(Guid actorId) =>
        new(new BlueprintRepository(_database.Context), new CredentialRepository(_database.Context), Broker(),
            new AuditLogRepository(_database.Context), new TestPrincipal(actorId));

    private IssueChatCredentialCommandHandler IssueChat(Guid actorId, CredentialBroker? broker = null) =>
        new(new CredentialRepository(_database.Context), broker ?? Broker(), new AuditLogRepository(_database.Context),
            new TestPrincipal(actorId));

    private IssueMailRelayCommandHandler IssueMail(Guid actorId) =>
        new(new CredentialRepository(_database.Context), Broker(), new AuditLogRepository(_database.Context),
            new TestPrincipal(actorId));

    private IssueDirectoryCredentialCommandHandler IssueDirectory(Guid actorId) =>
        new(new CredentialRepository(_database.Context), Broker(), new AuditLogRepository(_database.Context),
            new TestPrincipal(actorId));

    [TestMethod]
    public async Task ACredentialAndWhatItOpens_RoundTripWithoutTheSecretInPlaintext()
    {
        var (_, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var credential = Add("https://github.com/acme", ownerId, "token-1", "acme");
        credential.RecordSourceAccessVerification(BlueprintArtifactSourceType.Git, VerificationStatus.Reachable, "accepted", DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var loaded = await reading.Credentials.Include(row => row.SourceAccess).SingleAsync();
        var access = loaded.SourceAccess.Single();

        Assert.AreEqual("protected:token-1", Assert.IsInstanceOfType<PortalOrigin>(loaded.Origin).Secret!.Ciphertext);
        Assert.AreSequenceEqual(["https://github.com/acme"], [.. access.UrlPrefixes]);
        Assert.AreEqual(VerificationStatus.Reachable, access.VerificationStatus);
        Assert.IsFalse(access.IsCheckPending);
        Assert.IsTrue(loaded.Allows(CredentialPurpose.SourceAccess));
    }

    // ── Issuing ──

    // Why: the most specific credential is the one a fetch uses. Issuing the organisation's token for a repository
    // that has its own would silently present the wrong identity.
    [TestMethod]
    public async Task Issue_ForSourceAccess_ReturnsTheMostSpecificCredential_AndAuditsIt()
    {
        // Given
        var (actorId, ownerId, version) = await SeedVersionAsync("https://github.com/acme/secret-infra.git");
        Add("https://github.com/acme", ownerId, "organisation-token", "acme");
        var repository = Add("https://github.com/acme/secret-infra", ownerId, "repository-token", "secret-infra");
        await _database.Context.SaveChangesAsync();

        // When
        var issued = await IssueSource(actorId).Handle(
            new IssueSourceCredentialCommand(version.Id, Reason: "run 42"), default);
        await _database.Context.SaveChangesAsync();

        // Then
        var token = Assert.IsInstanceOfType<TokenAccess>(issued);
        Assert.AreEqual("repository-token", token.Token);
        Assert.AreEqual(repository.Id, token.CredentialId);
        Assert.AreEqual("SourceAccess", token.Purpose);
        Assert.AreEqual("Git", token.SourceType);

        await using var reading = _database.NewContext();
        var row = await reading.AuditLog.SingleAsync(entry => entry.EntityId == repository.Id
            && entry.EntityType == InfrastructureEntityTypes.Credential
            && entry.EventName == "credential-issued");
        Assert.Contains("run 42", row.Payload!);
        Assert.Contains("SourceAccess", row.Payload!);
    }

    [TestMethod]
    public async Task Issue_ForASourceNothingOpens_IsAnonymous()
    {
        var (actorId, ownerId, version) = await SeedVersionAsync("https://github.com/someone-else/charts");
        Add("https://github.com/acme", ownerId, "organisation-token", "acme");
        await _database.Context.SaveChangesAsync();

        Assert.IsNull(await IssueSource(actorId).Handle(new IssueSourceCredentialCommand(version.Id), default));
    }

    // Why: an organisation's URL is not something a git server answers for. The check goes to a repository a
    // blueprint actually fetches with this credential, chosen here so the caller cannot send the secret elsewhere.
    [TestMethod]
    public async Task IssueForCheck_PresentsTheCredentialAtASourceItOpens()
    {
        // Given
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var credential = Add("https://github.com/acme", ownerId, "organisation-token", "acme");
        await _database.Context.SaveChangesAsync();

        var handler = new IssueCredentialForCheckCommandHandler(
            new CredentialRepository(_database.Context),
            new BlueprintRepository(_database.Context),
            Broker(),
            new AuditLogRepository(_database.Context),
            new TestPrincipal(actorId));

        // When
        var checks = await handler.Handle(new IssueCredentialForCheckCommand(credential.Id, "SourceAccess"), default);

        // Then
        var check = Assert.IsInstanceOfType<IssuedSourceCheck>(checks!.Single());
        Assert.AreEqual("https://github.com/acme/infra", check.Address);
        Assert.AreEqual("Git", check.SourceType);
        Assert.IsTrue(check.NamedByBlueprint);
        Assert.AreEqual("organisation-token", Assert.IsInstanceOfType<TokenAccess>(check.Access).Token);
    }

    // ── What it opens ──

    // Why: two credentials with one prefix would make the most specific match a tie, and which token a fetch
    // presented would depend on row order.
    [TestMethod]
    public async Task OpeningAPrefixAnotherCredentialOpens_IsRefused()
    {
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        Add("https://github.com/acme", ownerId, "token", "acme");
        var other = Add(null, ownerId, "other", "other");
        await _database.Context.SaveChangesAsync();

        var handler = new ReplaceCredentialSourceAccessCommandHandler(
            new CredentialRepository(_database.Context), new TestPrincipal(actorId), new TestOwnershipGuard());

        var open = () => handler.Handle(
            new ReplaceCredentialSourceAccessCommand(other.Id, "Git", ["https://github.com/acme/"]), default).AsTask();

        Assert.Contains("already opens", (await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(open)).Message);
    }

    [TestMethod]
    public async Task Registering_WithWhatItOpens_OpensItAndAsksForACheck()
    {
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");

        var handler = new RegisterCredentialCommandHandler(
            new CredentialRepository(_database.Context), Protector, new TestPrincipal(actorId), new TestOwnershipGuard());

        var id = await handler.Handle(new RegisterCredentialCommand(
            "platform/acme", ownerId,
            new CredentialInput(HttpsToken: new HttpsTokenInput("x-access-token", "https://github.com", "token")),
            SourceType: "Git", UrlPrefixes: ["https://github.com/acme"]), default);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var access = (await reading.Credentials.Include(row => row.SourceAccess).SingleAsync(row => row.Id == id))
            .SourceAccess.Single();
        Assert.AreSequenceEqual(["https://github.com/acme"], [.. access.UrlPrefixes]);
        Assert.IsTrue(access.IsCheckPending);
    }

    // Why: a credential that was accepted with the old secret says nothing about the new one, and a stale "accepted"
    // is the answer somebody would rely on.
    [TestMethod]
    public async Task Rotate_ChecksWhatItOpensAgain_AndLeavesOtherCredentialsAlone()
    {
        // Given
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var credential = Add("https://github.com/acme", ownerId, "token", "acme");
        var other = Add("https://github.com/other", ownerId, "other-token", "other");
        foreach (var each in new[] { credential, other })
            each.RecordSourceAccessVerification(BlueprintArtifactSourceType.Git, VerificationStatus.Reachable, "accepted", DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        var handler = new RotateCredentialCommandHandler(
            new CredentialRepository(_database.Context), new ExecutionTargetRepository(_database.Context), Protector,
            new TestPrincipal(actorId), new TestOwnershipGuard());

        // When
        await handler.Handle(
            new RotateCredentialCommand(credential.Id, new CredentialInput(
                HttpsToken: new HttpsTokenInput("x-access-token", "https://github.com", "rotated"))), default);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var reading = _database.NewContext();
        var credentials = await reading.Credentials.Include(row => row.SourceAccess).ToDictionaryAsync(row => row.Id);
        var rotated = credentials[credential.Id];
        Assert.AreEqual("protected:rotated", Assert.IsInstanceOfType<PortalOrigin>(rotated.Origin).Secret!.Ciphertext);
        Assert.AreEqual(VerificationStatus.Unknown, rotated.SourceAccess.Single().VerificationStatus);
        Assert.IsTrue(rotated.SourceAccess.Single().IsCheckPending);
        Assert.AreEqual(VerificationStatus.Reachable, credentials[other.Id].SourceAccess.Single().VerificationStatus);
    }

    // Why: what a check found is recorded on the use it was about, by purpose and source type — the worker never
    // names anything but the credential it was given and what it was given it for.
    [TestMethod]
    public async Task RecordVerification_LandsOnTheTypeOfSourceItWasFor()
    {
        var (_, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var credential = Add("https://github.com/acme", ownerId, "token", "acme");
        await _database.Context.SaveChangesAsync();

        var handler = new RecordCredentialVerificationCommandHandler(
            new CredentialRepository(_database.Context), WorkflowFixtures.CheckStepResolver(_database.Context), new TestPrincipal(null),
            TimeProvider.System);

        await handler.Handle(new RecordCredentialVerificationCommand(
            credential.Id, "SourceAccess", "Unauthorized", SourceType: "Git", Message: "refused"), default);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var access = (await reading.Credentials.Include(row => row.SourceAccess).SingleAsync()).SourceAccess.Single();
        Assert.AreEqual(VerificationStatus.Unauthorized, access.VerificationStatus);
        Assert.AreEqual("refused", access.VerificationMessage);
        Assert.IsFalse(access.IsCheckPending);
    }

    // ── The directory (ADR010) ──

    private Credential AddDirectoryReader(Guid ownerId)
    {
        var reader = Credential.Declare(
            "okta", QualifiedName.In("platform", "okta"), new OktaTokenIdentity("https://acme.okta.com"), ownerId, null, null);
        reader.Reconcile(reader.Name, new OktaTokenIdentity("https://acme.okta.com"), reader.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: true, false, false, null);
        _database.Context.Credentials.Add(reader);
        return reader;
    }

    private Credential AddSlackApp(Guid ownerId)
    {
        var app = Credential.Declare("slack", QualifiedName.In("platform", "slack"), new SlackAppIdentity(), ownerId, null, null);
        app.Reconcile(app.Name, new SlackAppIdentity(), app.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: false, notifications: true, false, null);
        _database.Context.Credentials.Add(app);
        return app;
    }

    // Why: every post is the app's token leaving the Orchestrator, so it is audited like a fetch, and issued only for
    // the one credential the installation says posts.
    [TestMethod]
    public async Task Issue_ForNotifications_IssuesTheSlackAppsToken_AndAuditsIt()
    {
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var app = AddSlackApp(ownerId);
        await _database.Context.SaveChangesAsync();

        var access = await IssueChat(actorId).Handle(
            new IssueChatCredentialCommand("Slack", Reason: "Slack notification"), default);
        await _database.Context.SaveChangesAsync();

        Assert.AreEqual(app.Id, access!.CredentialId);
        Assert.AreEqual("xoxb-test", Assert.IsInstanceOfType<TokenAccess>(access).Token);
        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.AuditLog.AnyAsync(entry => entry.EntityId == app.Id && entry.EventName == "credential-issued"));
    }

    // ── The mail relay (ADR019) ──

    private Credential AddRelay(Guid ownerId)
    {
        var identity = new SmtpRelayIdentity("smtp://mail.acme.com:587", username: "lembos");
        var relay = Credential.Declare("mail", QualifiedName.In("platform", "mail"), identity, ownerId, null, null);
        relay.Reconcile(relay.Name, identity, relay.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: false, notifications: false, mail: true, null);
        _database.Context.Credentials.Add(relay);
        return relay;
    }

    // Why: the Worker holds no relay setting but who mail comes from — what it sends through, and how, is all here.
    [TestMethod]
    public async Task Issue_ForMail_IssuesTheRelay_WithWhereAndHowItIsReached_AndAuditsIt()
    {
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var relay = AddRelay(ownerId);
        await _database.Context.SaveChangesAsync();

        var access = await IssueMail(actorId).Handle(new IssueMailRelayCommand(Reason: "Mail"), default);
        await _database.Context.SaveChangesAsync();

        Assert.AreEqual(relay.Id, access!.CredentialId);
        Assert.AreEqual("smtp://mail.acme.com:587", access.Url);
        Assert.AreEqual("StartTls", access.Security);
        Assert.AreEqual("lembos", access.Username);
        Assert.AreEqual("relay-password", access.Password);
        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.AuditLog.AnyAsync(entry => entry.EntityId == relay.Id && entry.EventName == "credential-issued"));
    }

    [TestMethod]
    public async Task Issue_ForMail_WithNoRelay_SaysWhatToConfigure()
    {
        var (actorId, _, _) = await SeedVersionAsync("https://github.com/acme/infra");

        var issue = () => IssueMail(actorId).Handle(new IssueMailRelayCommand(), default).AsTask();

        Assert.Contains("uses:mail", (await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(issue)).Message);
    }

    [TestMethod]
    [DataRow("Slack", "SlackApp")]
    [DataRow("Teams", "TeamsBot")]
    public async Task Issue_ForNotifications_WithNothingPostingThere_SaysWhatToConfigure(string channel, string type)
    {
        var (actorId, _, _) = await SeedVersionAsync("https://github.com/acme/infra");

        var issue = () => IssueChat(actorId).Handle(new IssueChatCredentialCommand(channel), default).AsTask();

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(issue);
        Assert.Contains(type, refused.Message);
        Assert.Contains("uses:notifications", refused.Message);
    }

    // Why: Slack's app and Teams' bot are two credentials; issued without saying which, a post could be handed the
    // other's token. Email is no post: it is sent as the platform's mail.
    [TestMethod]
    [DataRow("", "Slack, Teams")]
    [DataRow("Email", "Slack, Teams")]
    public async Task Issue_ForNotifications_NamesTheChannelPostedTo(string channel, string expected)
    {
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        AddSlackApp(ownerId);
        await _database.Context.SaveChangesAsync();

        var issue = () => IssueChat(actorId).Handle(new IssueChatCredentialCommand(channel), default).AsTask();

        Assert.Contains(expected, (await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(issue)).Message);
    }

    // ── The Teams bot (ADR019) ──

    private const string BotAppId = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d";
    private const string Tenant = "72f988bf-86f1-41af-91ab-2d7cd011db47";

    private sealed class Entra(List<string> forms) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            forms.Add($"{request.RequestUri!.AbsolutePath} {await request.Content!.ReadAsStringAsync(ct)}");
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"connector-token","expires_in":3599}""")
            };
        }
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    // Why: the bot's client secret never leaves; every post is given a Connector token for the hour Entra issued it,
    // with the app and tenant it names — and it is audited as Teams', so the trail says which chat it went to.
    [TestMethod]
    public async Task Issue_ForTeams_MintsAConnectorTokenForTheBot_WithItsAppAndTenant_AndAuditsIt()
    {
        // Given
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var identity = new TeamsBotIdentity(BotAppId, Tenant);
        var bot = Credential.Declare("teams", QualifiedName.In("platform", "teams"), identity, ownerId, null, null);
        bot.Reconcile(bot.Name, identity, bot.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: false, notifications: true, false, null);
        _database.Context.Credentials.Add(bot);
        AddSlackApp(ownerId);
        await _database.Context.SaveChangesAsync();

        var forms = new List<string>();
        var broker = new CredentialBroker(
            new CredentialSecrets(Protector, new InstallationCredentialSecrets(new CredentialsConfig
            {
                Installation =
                {
                    ["teams"] = new InstallationCredentialConfig { Type = "TeamsBot", Notifications = true, Secret = "bot-secret" }
                }
            })),
            new Clients(new Entra(forms)),
            google: null!,
            TimeProvider.System);

        // When
        var access = await IssueChat(actorId, broker).Handle(
            new IssueChatCredentialCommand("Teams", Reason: "Teams notification"), default);
        await _database.Context.SaveChangesAsync();

        // Then
        var teams = Assert.IsInstanceOfType<TeamsBotAccess>(access);
        Assert.AreEqual(bot.Id, teams.CredentialId);
        Assert.AreEqual("connector-token", teams.Token);
        Assert.AreEqual(BotAppId, teams.AppId);
        Assert.AreEqual(Tenant, teams.TenantId);
        Assert.AreEqual("https://smba.trafficmanager.net/teams/", teams.ConnectorUrl);
        Assert.Contains($"/{Tenant}/oauth2/v2.0/token", Assert.ContainsSingle(forms));
        Assert.Contains("scope=https%3A%2F%2Fapi.botframework.com%2F.default", forms[0]);

        await using var reading = _database.NewContext();
        var issued = await reading.AuditLog.SingleAsync(entry => entry.EntityId == bot.Id && entry.EventName == "credential-issued");
        Assert.Contains("Teams", issued.Payload!);
    }

    // Why: a directory cannot be read anonymously, unlike a public source; answering null would leave a sync reading
    // nothing and archiving everyone, where refusing names the setting that is missing.
    [TestMethod]
    public async Task Issue_ForTheDirectory_WithNoCredentialReadingIt_SaysWhatToConfigure()
    {
        var (actorId, _, _) = await SeedVersionAsync("https://github.com/acme/infra");

        var issue = () => IssueDirectory(actorId).Handle(new IssueDirectoryCredentialCommand(), default).AsTask();

        Assert.Contains("platform:directory:credential", (await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(issue)).Message);
    }

    // Why: every read of the directory is a secret leaving the Orchestrator, so it is audited like a fetch.
    [TestMethod]
    public async Task Issue_ForTheDirectory_IssuesFromItsCredential_AndAuditsIt()
    {
        var (actorId, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var reader = AddDirectoryReader(ownerId);
        await _database.Context.SaveChangesAsync();

        var access = await IssueDirectory(actorId).Handle(new IssueDirectoryCredentialCommand(Reason: "Directory sync"), default);
        await _database.Context.SaveChangesAsync();

        Assert.AreEqual(reader.Id, access!.CredentialId);
        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.AuditLog.AnyAsync(entry => entry.EntityId == reader.Id && entry.EventName == "credential-issued"));
    }

    // Why: the sync records what it found without knowing which credential it read with — it may not even have been
    // issued one — so the record finds the directory's credential itself.
    [TestMethod]
    public async Task RecordDirectoryRead_LandsOnTheCredentialTheDirectoryIsReadWith()
    {
        var (_, ownerId, _) = await SeedVersionAsync("https://github.com/acme/infra");
        var reader = AddDirectoryReader(ownerId);
        await _database.Context.SaveChangesAsync();

        var recorded = await new RecordDirectoryReadCommandHandler(
                new CredentialRepository(_database.Context), WorkflowFixtures.CheckStepResolver(_database.Context), new TestPrincipal(null),
                TimeProvider.System)
            .Handle(new RecordDirectoryReadCommand("Reachable", RosterSize: 42), default);
        await _database.Context.SaveChangesAsync();

        Assert.AreEqual(reader.Id, recorded);
        await using var reading = _database.NewContext();
        var use = (await reading.Credentials.Include(row => row.Directory).SingleAsync()).Directory!;
        Assert.AreEqual(VerificationStatus.Reachable, use.VerificationStatus);
        Assert.AreEqual(42, use.RosterSize);
        Assert.IsNotNull(use.LastReadAt);
    }

    [TestMethod]
    public async Task RecordDirectoryRead_WithNoCredentialReadingIt_RecordsNothing()
    {
        var recorded = await new RecordDirectoryReadCommandHandler(
                new CredentialRepository(_database.Context), WorkflowFixtures.CheckStepResolver(_database.Context), new TestPrincipal(null),
                TimeProvider.System)
            .Handle(new RecordDirectoryReadCommand("Unauthorized", "no token"), default);

        Assert.IsNull(recorded);
    }
}
