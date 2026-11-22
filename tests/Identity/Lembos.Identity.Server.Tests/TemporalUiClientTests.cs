using Lembos.Core.Authorization;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Endpoints;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Temporal's web UI as a client of this server: registered where it runs, and only for administrators.
/// </summary>
/// <remarks>
/// Read from the shipped appsettings.json rather than built by hand, because the registration's shape — the
/// role it requires, the redirect path the UI calls back on — is the thing under test, and a copy in a test
/// would agree with itself whatever the file said.
/// </remarks>
[TestClass]
public class TemporalUiClientTests
{
    private sealed class ProductionHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Lembos.Identity.Server";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    internal static IdentityServerConfig Shipped(params (string Key, string Value)[] overrides)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .AddInMemoryCollection(overrides.ToDictionary(entry => entry.Key, string? (entry) => entry.Value))
            .Build();

        var config = new IdentityServerConfig();
        configuration.Bind(config);
        return config;
    }

    private static IReadOnlyList<string> ClientFailures(IdentityServerConfig config) =>
    [
        .. (new IdentityServerConfigValidator(new ProductionHost()).Validate(null, config).Failures ?? [])
            .Where(failure => failure.StartsWith("OpenIdConnect:Applications:temporal-ui", StringComparison.Ordinal))
    ];

    // Why: the UI authenticates and never authorizes, so whoever this server lets in can read every
    // workflow's inputs and terminate any of them. The role is the whole of its access control.
    [TestMethod]
    public void TheShippedRegistration_AdmitsAdministratorsOnly_AndCallsTheUiBack()
    {
        var client = Shipped().OpenIdConnect.Applications["temporal-ui"];

        Assert.AreEqual("Administrator", client.RequiredRole);
        Assert.AreSequenceEqual(["/auth/sso/callback"], client.RedirectPaths);
        Assert.AreSequenceEqual(["authorization_code"], client.GrantTypes);
    }

    // Why: the UI is optional. An installation that does not run it must start, and must not register a
    // redirect against an origin nobody serves.
    [TestMethod]
    public void WithoutAnOrigin_TheRegistrationIsValid_AndCountsAsRetired()
    {
        var config = Shipped();

        Assert.IsEmpty(ClientFailures(config));
        Assert.AreSequenceEqual(["temporal-ui"], OpenIdConnectSeeder.Undeclared(["temporal-ui"], config).ToList());
    }

    // Why: the UI sends no code challenge, so the secret it redeems the code with is the only thing that stops
    // an intercepted code being spent by somebody else.
    [TestMethod]
    public void WithAnOriginAndNoSecret_TheRegistrationIsRefused()
    {
        var config = Shipped(("OpenIdConnect:Applications:temporal-ui:BaseUrl", "https://temporal.example.org"));

        var failure = Assert.ContainsSingle(ClientFailures(config));

        Assert.Contains("OpenIdConnect:Applications:temporal-ui:Secret", failure);
    }

    [TestMethod]
    public void WithAnOriginAndASecret_TheRegistrationIsValid()
    {
        var config = Shipped(
            ("OpenIdConnect:Applications:temporal-ui:BaseUrl", "https://temporal.example.org"),
            ("OpenIdConnect:Applications:temporal-ui:Secret", "c2VjcmV0"));

        Assert.IsEmpty(ClientFailures(config));
        Assert.IsEmpty(OpenIdConnectSeeder.Undeclared(["temporal-ui"], config));
    }

    // Why: PKCE stopped being required server-wide so the UI could sign in. Every other client must still carry
    // the requirement in its registration, or the Portal's codes would become redeemable without a verifier.
    [TestMethod]
    public void PkceIsStillRequired_OfEveryShippedClientButTheUi()
    {
        var applications = Shipped().OpenIdConnect.Applications;

        var portal = OpenIdConnectSeeder.BuildDescriptor("portal", applications["portal"], [new Uri("https://portal.example.org")]);
        var ui = OpenIdConnectSeeder.BuildDescriptor("temporal-ui", applications["temporal-ui"], [new Uri("https://temporal.example.org")]);

        Assert.Contains(OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange, portal.Requirements);
        Assert.DoesNotContain(OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange, ui.Requirements);
    }

    // Why: a role nobody can hold looks like a guard and is a locked door, and a misspelled one is exactly that.
    [TestMethod]
    public void ARequiredRoleThatIsNotBuiltIn_IsRefused()
    {
        var config = Shipped(
            ("OpenIdConnect:Applications:temporal-ui:BaseUrl", "https://temporal.example.org"),
            ("OpenIdConnect:Applications:temporal-ui:Secret", "c2VjcmV0"),
            ("OpenIdConnect:Applications:temporal-ui:RequiredRole", "Administrators"));

        var failure = Assert.ContainsSingle(ClientFailures(config));

        Assert.Contains("RequiredRole", failure);
    }
}

/// <summary>
/// The refusal itself: what the authorization endpoint answers a person without the client's role.
/// </summary>
[TestClass]
public class RequiredRoleTests
{
    private sealed class RoleStore(params string[] roles) : IUserRoleStore<ApplicationUser>
    {
        public Task<bool> IsInRoleAsync(ApplicationUser user, string roleName, CancellationToken cancellationToken) =>
            Task.FromResult(roles.Contains(roleName, StringComparer.OrdinalIgnoreCase));

        public Task<IList<string>> GetRolesAsync(ApplicationUser user, CancellationToken cancellationToken) =>
            Task.FromResult<IList<string>>([.. roles]);

        public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken cancellationToken) =>
            Task.FromResult(user.Id.ToString());

        // Not reached by the refusal; throwing says so if that ever changes.
        public Task AddToRoleAsync(ApplicationUser user, string roleName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RemoveFromRoleAsync(ApplicationUser user, string roleName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IList<ApplicationUser>> GetUsersInRoleAsync(string roleName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetNormalizedUserNameAsync(ApplicationUser user, string? normalizedName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private static UserManager<ApplicationUser> Holding(params string[] roles) => new(
        new RoleStore(roles),
        Options.Create(new IdentityOptions()),
        new PasswordHasher<ApplicationUser>(),
        [],
        [],
        new UpperInvariantLookupNormalizer(),
        new IdentityErrorDescriber(),
        new ServiceCollection().BuildServiceProvider(),
        NullLogger<UserManager<ApplicationUser>>.Instance);

    private static IdentityServerConfig Requiring(string? role)
    {
        var config = new IdentityServerConfig();
        config.OpenIdConnect.Applications["temporal-ui"] =
            new OpenIdConnectApplicationConfig { DisplayName = "Temporal Web UI", RequiredRole = role };
        return config;
    }

    private static Task<IResult?> Authorize(UserManager<ApplicationUser> users, IdentityServerConfig config) =>
        OpenIdConnectEndpoints.RefuseUnlessRoleHeldAsync(
            new OpenIddictRequest { ClientId = "temporal-ui" }, new ApplicationUser { Id = Guid.CreateVersion7(), DisplayName = "Ada Lovelace" }, users, config);

    // Why: THE guard. The UI asks Identity who somebody is and lets them in; a Contributor signed in there could
    // terminate any workflow in the platform. Refused here, before a code exists, nothing after has to decide.
    [TestMethod]
    public async Task APersonWithoutTheRole_IsRefusedAccessDenied()
    {
        var refused = await Authorize(Holding(BuiltInRoles.ContributorName), Requiring(BuiltInRoles.AdministratorName));

        var forbid = Assert.IsInstanceOfType<ForbidHttpResult>(refused);
        Assert.AreEqual(
            OpenIddictConstants.Errors.AccessDenied,
            forbid.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error]);
    }

    [TestMethod]
    public async Task AnAdministrator_IsLetIn()
    {
        Assert.IsNull(await Authorize(Holding(BuiltInRoles.AdministratorName), Requiring(BuiltInRoles.AdministratorName)));
    }

    // Why: the Portal requires no role; adding the check must not lock everybody out of it.
    [TestMethod]
    public async Task AClientRequiringNoRole_LetsAnyoneIn()
    {
        Assert.IsNull(await Authorize(Holding(), Requiring(null)));
    }

    // Why: the account page lists the applications someone can open with the same rule, so a Contributor is not
    // offered a link to Temporal's web UI that ends in "access denied".
    [TestMethod]
    [DataRow(BuiltInRoles.ContributorName, false)]
    [DataRow(BuiltInRoles.MaintainerName, false)]
    [DataRow(BuiltInRoles.AdministratorName, true)]
    public void TheShippedUiRegistration_IsOfferedTo_AdministratorsOnly(string role, bool offered)
    {
        var client = TemporalUiClientTests.Shipped().OpenIdConnect.Applications["temporal-ui"];

        Assert.AreEqual(offered, client.Admits([role]));
    }
}
