using System.Net;
using System.Text;
using System.Text.Json;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Notifications;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>
/// Teams as the installation's bot sees it, against stand-ins for Entra, Graph and the Bot Connector: who a person is,
/// and whether a channel is one the bot could post in (ADR019).
/// </summary>
[TestClass]
public class TeamsDirectoryReaderTests
{
    private const string Tenant = "72f988bf-86f1-41af-91ab-2d7cd011db47";
    private const string TeamGroup = "02bd9fd6-8f93-4758-87c3-1fb73740a315";
    private const string General = "19:general0000000000000000000000000@thread.tacv2";
    private const string Alerts = "19:a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6@thread.tacv2";

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _database = new OrchestratorDatabase();
        var (_, owner) = TestData.SeedPrincipals(_database.Context);

        var identity = new TeamsBotIdentity("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", Tenant);
        var bot = Credential.Declare("teams", QualifiedName.In("platform", "teams"), identity, owner.Id, null, null);
        bot.Reconcile(bot.Name, identity, bot.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: false, notifications: true, false, null);
        _database.Context.Credentials.Add(bot);
        await _database.Context.SaveChangesAsync();
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>Entra, Graph and the Connector at once, each answering by the path asked; anything else is a 404.</summary>
    private sealed class Cloud(Dictionary<string, HttpResponseMessage> answers) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;

            if (uri.Host == "login.microsoftonline.com")
            {
                var form = await request.Content!.ReadAsStringAsync(ct);
                return Json(new { access_token = form.Contains("graph.microsoft.com", StringComparison.Ordinal) ? "graph-token" : "connector-token", expires_in = 3599 });
            }

            var asked = $"{uri.Host}{Uri.UnescapeDataString(uri.PathAndQuery)}";
            Asked.Add($"{request.Headers.Authorization?.Parameter} {asked}");

            return answers.TryGetValue(asked, out var answer) ? answer : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private TeamsDirectoryReader Directory(Cloud microsoft)
    {
        var config = new CredentialsConfig
        {
            Installation = { ["teams"] = new InstallationCredentialConfig { Type = "TeamsBot", Notifications = true, Secret = "bot-secret" } }
        };
        var clients = new Clients(microsoft);
        var broker = new CredentialBroker(
            new CredentialSecrets(new NoProtector(), new InstallationCredentialSecrets(config)), clients,
            new GoogleTokens(clients, new NoGoogleIdentity(), TimeProvider.System), TimeProvider.System);

        return new TeamsDirectoryReader(new CredentialRepository(_database.Context), broker, clients);
    }

    /// <summary>Google, never asked by the Teams directory.</summary>
    private sealed class NoGoogleIdentity : IGoogleIdentity
    {
        public Task<string> TokenAsync(CancellationToken ct) => throw new InvalidOperationException("Google is not asked here.");
    }

    private static TeamsChannelLink Link(string channel = Alerts, string tenant = Tenant) =>
        new(TeamGroup, channel, tenant);

    private static Dictionary<string, HttpResponseMessage> ATeamTheBotIsIn() => new()
    {
        [$"graph.microsoft.com/v1.0/teams/{TeamGroup}/primaryChannel?$select=id"] = Json(new { id = General }),
        [$"smba.trafficmanager.net/teams/v3/teams/{General}"] = Json(new { id = General, name = "Platform", aadGroupId = TeamGroup }),
        [$"smba.trafficmanager.net/teams/v3/teams/{General}/conversations"] = Json(new
        {
            conversations = new object[] { new { id = General, name = (string?)null }, new { id = Alerts, name = "Alerts" } }
        })
    };

    // ── A person ──

    [TestMethod]
    public async Task APerson_IsFoundByTheNameTheySignInWith()
    {
        var microsoft = new Cloud(new Dictionary<string, HttpResponseMessage>
        {
            ["graph.microsoft.com/v1.0/users/ada@example.test?$select=id,displayName"] =
                Json(new { id = "6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", displayName = "Ada Lovelace" })
        });

        var person = await Directory(microsoft).PersonAsync("ada@example.test");

        Assert.AreEqual(new TeamsPerson("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", "Ada Lovelace"), person);
        Assert.StartsWith("graph-token ", Assert.ContainsSingle(microsoft.Asked));
    }

    // Why: an organisation whose sign-in names are not its addresses still knows each person by their address.
    [TestMethod]
    public async Task APersonWhoseSignInIsNotTheirAddress_IsFoundByTheirAddress()
    {
        var microsoft = new Cloud(new Dictionary<string, HttpResponseMessage>
        {
            ["graph.microsoft.com/v1.0/users?$filter=mail eq 'ada@example.test'&$select=id,displayName"] =
                Json(new { value = new[] { new { id = "6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", displayName = "Ada Lovelace" } } })
        });

        var person = await Directory(microsoft).PersonAsync("ada@example.test");

        Assert.AreEqual("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", person.ObjectId);
    }

    [TestMethod]
    public async Task APersonEntraHasNot_IsRefused_NamingTheAddress()
    {
        var microsoft = new Cloud(new Dictionary<string, HttpResponseMessage>
        {
            ["graph.microsoft.com/v1.0/users?$filter=mail eq 'nobody@example.test'&$select=id,displayName"] =
                Json(new { value = Array.Empty<object>() })
        });

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Directory(microsoft).PersonAsync("nobody@example.test"));

        Assert.AreEqual("Microsoft Entra has nobody with the address nobody@example.test.", refused.Message);
    }

    // Why: Graph's own answer — Authorization_RequestDenied — says nothing an administrator can act on; the permission
    // to grant does.
    [TestMethod]
    public async Task ABotThatMayNotLookPeopleUp_IsRefused_NamingThePermission()
    {
        var microsoft = new Cloud(new Dictionary<string, HttpResponseMessage>
        {
            ["graph.microsoft.com/v1.0/users/ada@example.test?$select=id,displayName"] = Json(
                new { error = new { code = "Authorization_RequestDenied", message = "Insufficient privileges." } },
                HttpStatusCode.Forbidden)
        });

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Directory(microsoft).PersonAsync("ada@example.test"));

        Assert.Contains("User.Read.All", refused.Message);
    }

    // ── A channel ──

    [TestMethod]
    public async Task AChannel_IsNamedByItsTeamAndItself()
    {
        var microsoft = new Cloud(ATeamTheBotIsIn());

        Assert.AreEqual("Platform › Alerts", await Directory(microsoft).ChannelAsync(Link()));
        Assert.IsTrue(microsoft.Asked.Where(each => each.Contains("smba.trafficmanager.net", StringComparison.Ordinal))
            .All(each => each.StartsWith("connector-token ", StringComparison.Ordinal)), "the Connector is asked with its own token");
    }

    // Why: the Connector names General nothing, its id being the team's own.
    [TestMethod]
    public async Task TheTeamsGeneral_IsNamedSo() =>
        Assert.AreEqual("Platform › General", await Directory(new Cloud(ATeamTheBotIsIn())).ChannelAsync(Link(General)));

    // Why: a bot posts only in its own tenant; another organisation's channel would be a code that never arrives.
    [TestMethod]
    public async Task AnotherOrganisationsChannel_IsRefused_BeforeAnythingIsAsked()
    {
        var microsoft = new Cloud(ATeamTheBotIsIn());

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Directory(microsoft).ChannelAsync(Link(tenant: "11111111-2222-3333-4444-555555555555")));

        Assert.Contains("another organisation's Teams", refused.Message);
        Assert.IsEmpty(microsoft.Asked);
    }

    // Why: the Connector refuses a team the bot was never added to as it would refuse the post; said here, the person
    // adding the channel knows to add the app first.
    [TestMethod]
    public async Task ATeamTheBotIsNotIn_IsRefused_SayingToAddTheApp()
    {
        var answers = ATeamTheBotIsIn();
        answers[$"smba.trafficmanager.net/teams/v3/teams/{General}"] = Json(
            new { error = new { code = "BotNotInConversationRoster", message = "The bot is not part of the conversation roster." } },
            HttpStatusCode.Forbidden);

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Directory(new Cloud(answers)).ChannelAsync(Link()));

        Assert.Contains("Add the Lembos app to the team first", refused.Message);
    }

    [TestMethod]
    public async Task AChannelTheConnectorDoesNotList_IsRefused_AsPrivateOrNotTheTeams()
    {
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Directory(new Cloud(ATeamTheBotIsIn())).ChannelAsync(Link("19:private0000000000000000000000000@thread.tacv2")));

        Assert.Contains("not in Platform, or is private", refused.Message);
    }

    [TestMethod]
    public async Task ATeamGraphDoesNotKnow_IsRefused()
    {
        var answers = ATeamTheBotIsIn();
        answers.Remove($"graph.microsoft.com/v1.0/teams/{TeamGroup}/primaryChannel?$select=id");

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Directory(new Cloud(answers)).ChannelAsync(Link()));

        Assert.Contains("no team for that link", refused.Message);
    }

    [TestMethod]
    public async Task ABotThatMayNotReadChannels_IsRefused_NamingThePermission()
    {
        var answers = ATeamTheBotIsIn();
        answers[$"graph.microsoft.com/v1.0/teams/{TeamGroup}/primaryChannel?$select=id"] = Json(
            new { error = new { code = "Forbidden", message = "Missing role permissions on the request." } },
            HttpStatusCode.Forbidden);

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Directory(new Cloud(answers)).ChannelAsync(Link()));

        Assert.Contains("Channel.ReadBasic.All", refused.Message);
    }

    private sealed class NoProtector : ICredentialProtector
    {
        public ProtectedSecret Protect(CredentialMaterial material) => throw new InvalidOperationException("Nothing is stored here.");

        public CredentialMaterial Unprotect(ProtectedSecret secret) => throw new InvalidOperationException("Nothing is stored here.");
    }
}
