using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Endpoints;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// A team's machine arriving over the admin surface: the account, its client and its credential.
/// </summary>
/// <remarks>
/// Against OpenIddict's own stores on a real relational database, because the claim under test is that the
/// registration exists with the secret the Orchestrator minted — which only the manager that hashes and
/// verifies it can answer.
/// </remarks>
[TestClass]
public class ServiceAccountSyncTests
{
    private static readonly Guid AccountId = Guid.CreateVersion7();

    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection).UseOpenIddict());
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddOpenIddict().AddCore(options =>
            options.UseEntityFrameworkCore().UseDbContext<ApplicationDbContext>());

        _services = services.BuildServiceProvider();

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreated();
    }

    [TestCleanup]
    public void Teardown()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    private static AdminEndpoints.SyncedKey Key(string keyId)
    {
        using var rsa = RSA.Create(2048);
        return new AdminEndpoints.SyncedKey(keyId, rsa.ExportSubjectPublicKeyInfoPem());
    }

    private static AdminEndpoints.SyncServiceAccountRequest Request(
        string status = "Active",
        IReadOnlyList<AdminEndpoints.RoleDescriptor>? roles = null,
        IReadOnlyList<AdminEndpoints.SyncedKey>? keys = null) =>
        new("github-actions-ab12cd", "GitHub Actions", status, RequiresDelegation: false, roles ?? [], keys ?? [Key("key-one")]);

    private async Task<IResult> SyncAsync(AdminEndpoints.SyncServiceAccountRequest request, Guid? id = null)
    {
        await using var scope = _services.CreateAsyncScope();
        var provider = scope.ServiceProvider;

        return await AdminEndpoints.SyncServiceAccountAsync(
            id ?? AccountId,
            request,
            provider.GetRequiredService<UserManager<ApplicationUser>>(),
            provider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
            provider.GetRequiredService<IOpenIddictApplicationManager>(),
            provider.GetRequiredService<IOpenIddictTokenManager>(),
            provider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance,
            CancellationToken.None);
    }

    private async Task<T> WithAsync<T>(Func<IServiceProvider, Task<T>> read)
    {
        await using var scope = _services.CreateAsyncScope();
        return await read(scope.ServiceProvider);
    }

    // Why: the whole of what creation has to leave behind. An account the token endpoint can resolve the
    // client to, under the Orchestrator's id; a confidential client that verifies assertions against the key
    // set and may use the one grant a machine acts under; and the roles, applied before the membership.
    [TestMethod]
    public async Task AFirstSync_CreatesTheAccountAndRegistersItsClient()
    {
        // Given
        var role = new AdminEndpoints.RoleDescriptor(
            Guid.CreateVersion7(), "artifact-publishers", [PermissionNames.InfrastructureArtifactsWrite]);

        // When
        var result = await SyncAsync(Request(roles: [role]));

        // Then
        Assert.IsInstanceOfType<Ok<AdminEndpoints.SyncServiceAccountResponse>>(result);

        var account = await WithAsync(async provider =>
            await provider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(AccountId.ToString()));
        Assert.IsNotNull(account);
        Assert.AreEqual(AccountType.Service, account.Type);
        Assert.AreEqual("github-actions-ab12cd", account.ClientId);
        Assert.AreEqual(UserStatus.Active, account.Status);
        Assert.IsNull(account.Email);

        var roles = await WithAsync(async provider =>
            await provider.GetRequiredService<UserManager<ApplicationUser>>().GetRolesAsync(
                (await provider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(AccountId.ToString()))!));
        Assert.AreSequenceEqual(["artifact-publishers"], [.. roles]);

        await WithAsync(async provider =>
        {
            var applications = provider.GetRequiredService<IOpenIddictApplicationManager>();
            var client = await applications.FindByClientIdAsync("github-actions-ab12cd");

            Assert.IsNotNull(client);
            Assert.AreEqual(OpenIddictConstants.ClientTypes.Confidential, await applications.GetClientTypeAsync(client));
            Assert.AreSequenceEqual(["key-one"], [.. (await applications.GetJsonWebKeySetAsync(client))!.Keys.Select(key => key.KeyId)]);
            Assert.IsTrue(await applications.HasPermissionAsync(client, OpenIddictConstants.Permissions.GrantTypes.ClientCredentials));
            Assert.IsFalse(await applications.HasPermissionAsync(client, OpenIddictConstants.Permissions.GrantTypes.TokenExchange));
            return true;
        });
    }



    // Why: the set is replaced whole on every sync, which is how a removed key stops verifying — and an
    // archival closes the account, which is what the token endpoint checks before the keys.
    [TestMethod]
    public async Task ALaterSync_ReplacesTheKeySet_AndClosesAnArchivedAccount()
    {
        // Given
        using var second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var two = new AdminEndpoints.SyncedKey("key-two", second.ExportSubjectPublicKeyInfoPem());

        // When
        var created = await SyncAsync(Request());
        var replaced = await SyncAsync(Request(status: "Archived", keys: [two]));

        // Then
        Assert.IsInstanceOfType<Ok<AdminEndpoints.SyncServiceAccountResponse>>(created);
        Assert.IsInstanceOfType<Ok<AdminEndpoints.SyncServiceAccountResponse>>(replaced);

        await WithAsync(async provider =>
        {
            var account = await provider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(AccountId.ToString());
            Assert.AreEqual(UserStatus.Disabled, account!.Status);

            var applications = provider.GetRequiredService<IOpenIddictApplicationManager>();
            var client = await applications.FindByClientIdAsync("github-actions-ab12cd");

            Assert.IsNotNull(client);
            var keys = await applications.GetJsonWebKeySetAsync(client);
            Assert.IsNotNull(keys);
            Assert.AreSequenceEqual(["key-two"], [.. keys.Keys.Select(key => key.KeyId)]);
            return true;
        });
    }

    // Why: the Orchestrator never leaves an active key account keyless, so an empty set here is the two
    // services disagreeing — and a client registered with nothing to verify is worse than a refusal.
    [TestMethod]
    public async Task AnAccountInServiceWithNoKeys_IsRefused()
    {
        // When
        var result = await SyncAsync(Request(keys: []));

        // Then
        Assert.IsInstanceOfType<ProblemHttpResult>(result);
        Assert.AreEqual(StatusCodes.Status409Conflict, ((ProblemHttpResult)result).StatusCode);
    }

    // Why: the declared accounts are the seeder's, and a secret written here would be overwritten by the next
    // start after a team had been handed it. The refusal is what keeps the Orchestrator honest about which
    // accounts it may mint credentials for.
    [TestMethod]
    public async Task ADeclaredClient_IsRefused()
    {
        // When
        var result = await SyncAsync(Request() with { ClientId = BuiltInServiceAccounts.ExecutionAgent.ClientId });

        // Then
        Assert.IsInstanceOfType<ProblemHttpResult>(result);
        Assert.AreEqual(StatusCodes.Status409Conflict, ((ProblemHttpResult)result).StatusCode);
    }

    // Why: the Orchestrator refuses a machine-only role on a team's machine, so reaching here means the two
    // services disagree — and the loud answer is the one that gets noticed, as it is for a person.
    [TestMethod]
    public async Task AMachineOnlyRole_IsRefused()
    {
        // Given
        var role = new AdminEndpoints.RoleDescriptor(
            Guid.CreateVersion7(), "operators", [InternalPermissionNames.Execution.TargetSessions]);

        // When
        var result = await SyncAsync(Request(roles: [role]));

        // Then
        Assert.IsInstanceOfType<ProblemHttpResult>(result);
        Assert.AreEqual(StatusCodes.Status409Conflict, ((ProblemHttpResult)result).StatusCode);
    }
}
