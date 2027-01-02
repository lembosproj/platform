using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>The AI tools' client and what a person agreed to through it, in OpenIddict's own store.</summary>
[TestClass]
public class DelegationGrantsTests
{
    private const string Person = "ada";
    private const string Agent = "agent-runner";
    private const string Tools = "lembos-mcp";

    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;
    private IServiceScope _scope = null!;

    public TestContext TestContext { get; set; } = null!;

    private IOpenIddictApplicationManager Applications => _scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();

    private IOpenIddictAuthorizationManager Authorizations => _scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();

    private IOpenIddictTokenManager Tokens => _scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

    private DelegationGrants Grants => _scope.ServiceProvider.GetRequiredService<DelegationGrants>();

    [TestInitialize]
    public async Task SetupAsync()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        await _connection.OpenAsync(TestContext.CancellationToken);

        var config = TemporalUiClientTests.Shipped(($"OpenIdConnect:Applications:{Tools}:BaseUrl", "https://mcp.example.org"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection).UseOpenIddict());
        services.AddOpenIddict().AddCore(options => options.UseEntityFrameworkCore().UseDbContext<ApplicationDbContext>());
        services.AddSingleton(Options.Create(config));
        services.AddScoped<DelegationGrants>();
        _services = services.BuildServiceProvider();
        _scope = _services.CreateScope();

        await _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database
            .EnsureCreatedAsync(TestContext.CancellationToken);
        await Applications.CreateAsync(
            OpenIdConnectSeeder.BuildDescriptor(
                Tools, config.OpenIdConnect.Applications[Tools], [new Uri("https://mcp.example.org")]),
            TestContext.CancellationToken);
        await Applications.CreateAsync(
            new OpenIddictApplicationDescriptor
            {
                ClientId = Agent,
                ClientType = OpenIddictConstants.ClientTypes.Public,
                Permissions =
                {
                    OpenIddictConstants.Permissions.Prefixes.GrantType + OpenIddictConstants.GrantTypes.TokenExchange
                }
            },
            TestContext.CancellationToken);
    }

    [TestCleanup]
    public void Teardown()
    {
        _scope.Dispose();
        _services.Dispose();
        _connection.Dispose();
    }

    // Why: a person withdraws because of one tool. Agreeing to another later must not let the first one back in, and
    // it would: every tool's access is worked out again from the same grant each time it renews its token.
    [TestMethod]
    public async Task ATool_StaysSignedOut_AfterThePersonWithdrawsAndAgreesToAnother()
    {
        // Given a tool that is signed in
        await Grants.GrantAsync(Person, Agent, TestContext.CancellationToken);
        var signIn = await SignedInAsync(Person);
        var refreshToken = await TokenAsync(Tools, Person, OpenIddictConstants.TokenTypeIdentifiers.RefreshToken, signIn);
        var anotherPersons = await SignedInAsync("grace");

        // When the person withdraws, and later agrees to another tool
        Assert.IsTrue(await Grants.RevokeAsync(Person, Agent, TestContext.CancellationToken));
        await Grants.GrantAsync(Person, Agent, TestContext.CancellationToken);

        // Then the first one's sign-in is still ended, and nobody else's is
        Assert.IsTrue(await Grants.IsGrantedAsync(Person, Agent, TestContext.CancellationToken));
        Assert.AreEqual(OpenIddictConstants.Statuses.Revoked, await StatusOfAsync(signIn));
        Assert.AreEqual(OpenIddictConstants.Statuses.Valid, await StatusOfAsync(anotherPersons));

        // Nor does the account page list it as signed in
        Assert.AreEqual(OpenIddictConstants.Statuses.Revoked, await TokenStatusAsync(refreshToken));
    }

    // Why: a person withdraws to stop a tool now. The token an agent reads with is exchanged and belongs to no
    // authorization, so revoking those alone left the tool reading until it expired.
    [TestMethod]
    public async Task ATokenTheAgentAlreadyHolds_EndsWithTheWithdrawal()
    {
        await Grants.GrantAsync(Person, Agent, TestContext.CancellationToken);
        var held = await TokenAsync(Agent, Person, OpenIddictConstants.TokenTypeIdentifiers.AccessToken);
        var anotherPersons = await TokenAsync(Agent, "grace", OpenIddictConstants.TokenTypeIdentifiers.AccessToken);

        await Grants.RevokeAsync(Person, Agent, TestContext.CancellationToken);

        Assert.AreEqual(OpenIddictConstants.Statuses.Revoked, await TokenStatusAsync(held));
        Assert.AreEqual(OpenIddictConstants.Statuses.Valid, await TokenStatusAsync(anotherPersons));
    }

    [TestMethod]
    public async Task TheAccountPage_SaysSinceWhenAnAccountMayAct()
    {
        await Grants.GrantAsync(Person, Agent, TestContext.CancellationToken);

        var granted = await Grants.DetailsForSubjectAsync(Person, TestContext.CancellationToken);

        Assert.IsNotNull(granted.Single().Since);
    }

    // Why: a tool listens on whichever port is free, so its address is registered without one. Refused, the person
    // sees an error page after choosing to connect, and nothing tells the tool.
    [TestMethod]
    [DataRow("http://localhost:53682/callback", true)]
    [DataRow("http://127.0.0.1:53682/callback", true)]
    [DataRow("http://localhost:8787/oauth/callback", true)]
    [DataRow("http://127.0.0.1:33418/", true)]
    [DataRow("http://localhost:53682/elsewhere", false)]
    [DataRow("https://tool.example.org/callback", false)]
    public async Task AToolOnThePersonsMachine_MayUseAnyPort(string address, bool accepted)
    {
        var client = await Applications.FindByClientIdAsync(Tools, TestContext.CancellationToken);

        Assert.AreEqual(
            accepted, await Applications.ValidateRedirectUriAsync(client!, address, TestContext.CancellationToken));
    }

    private async Task<string> SignedInAsync(string person)
    {
        var client = await Applications.FindByClientIdAsync(Tools, TestContext.CancellationToken);
        var authorization = await Authorizations.CreateAsync(
            new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = await Applications.GetIdAsync(client!, TestContext.CancellationToken),
                Subject = person,
                Status = OpenIddictConstants.Statuses.Valid,
                Type = OpenIddictConstants.AuthorizationTypes.AdHoc
            },
            TestContext.CancellationToken);

        return (await Authorizations.GetIdAsync(authorization, TestContext.CancellationToken))!;
    }

    private async Task<string> TokenAsync(string clientId, string person, string type, string? authorization = null)
    {
        var client = await Applications.FindByClientIdAsync(clientId, TestContext.CancellationToken);
        var token = await Tokens.CreateAsync(
            new OpenIddictTokenDescriptor
            {
                ApplicationId = await Applications.GetIdAsync(client!, TestContext.CancellationToken),
                AuthorizationId = authorization,
                Subject = person,
                Status = OpenIddictConstants.Statuses.Valid,
                Type = type
            },
            TestContext.CancellationToken);

        return (await Tokens.GetIdAsync(token, TestContext.CancellationToken))!;
    }

    /// <summary>Read afresh: tokens are revoked in the database at once, past the ones this scope has loaded.</summary>
    private async Task<string?> TokenStatusAsync(string id)
    {
        using var later = _services.CreateScope();
        var tokens = later.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

        return await tokens.GetStatusAsync(
            (await tokens.FindByIdAsync(id, TestContext.CancellationToken))!, TestContext.CancellationToken);
    }

    private async Task<string?> StatusOfAsync(string id) =>
        await Authorizations.GetStatusAsync(
            (await Authorizations.FindByIdAsync(id, TestContext.CancellationToken))!, TestContext.CancellationToken);
}
