using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Whether an archived account may still begin — or resume — a session.
/// </summary>
/// <remarks>
/// This is the guard that makes deprovisioning mean something. The status check used to be written out at
/// the login form and at the password grant, and nowhere else; every grant that <em>resumes</em> a session
/// went through <see cref="SignInManager{TUser}.CanSignInAsync"/> instead, which did not consult it. The
/// refresh token is the one that mattered: the token endpoint calls this method as its "still allowed to
/// sign in" gate, so a leaver kept minting access tokens for the fourteen days a refresh token lives.
/// <para>
/// Tested on the manager rather than through the endpoint, for the reason this project exists: the guard
/// refuses or it does not, and a running Postgres cannot make that answer any truer.
/// </para>
/// </remarks>
[TestClass]
public class ArchivedAccountTests
{
    private static ServiceAccountSignInManager Manager()
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddAuthentication()
            .Services
            .BuildServiceProvider();

        var store = new SignInFakeUserStore();

        var users = new UserManager<ApplicationUser>(
            store,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            [],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            services,
            NullLogger<UserManager<ApplicationUser>>.Instance);

        return new ServiceAccountSignInManager(
            users,
            new HttpContextAccessor(),
            new UserClaimsPrincipalFactory<ApplicationUser>(
                users, Options.Create(new IdentityOptions())),
            Options.Create(new IdentityOptions()),
            NullLogger<SignInManager<ApplicationUser>>.Instance,
            services.GetRequiredService<IAuthenticationSchemeProvider>(),
            new DefaultUserConfirmation<ApplicationUser>(),
            new AdministratorSecondFactor(required: false));
    }

    private static ApplicationUser Account(UserStatus status, AccountType type = AccountType.Human) => new()
    {
        Id = Guid.CreateVersion7(),
        DisplayName = "Ada Lovelace",
        UserName = "ada@lembos.test",
        Email = "ada@lembos.test",
        EmailConfirmed = true,
        Status = status,
        Type = type
    };

    // Why: THE test for this fix. Archiving sets Disabled, and until this guard existed the refresh-token
    // grant kept honouring the account — so the directory sync retired a leaver whose Portal session carried
    // on working. The endpoint that archives is not the thing that has to hold; this is.
    [TestMethod]
    public async Task AnArchivedAccountCannotSignIn()
    {
        Assert.IsFalse(await Manager().CanSignInAsync(Account(UserStatus.Disabled)));
    }

    // Why: the guard has to be narrow or it breaks onboarding. Invited is the status every person holds until
    // their first successful sign-in promotes them to Active — and that promotion happens *after*
    // PreSignInCheck has already called this method. Refusing every non-Active status here would refuse the
    // one sign-in invite acceptance depends on, and nobody invited could ever activate.
    [TestMethod]
    public async Task AnInvitedAccountCanStillSignInSoItCanBeActivated()
    {
        Assert.IsTrue(await Manager().CanSignInAsync(Account(UserStatus.Invited)));
    }

    // Why: a guard that refused everybody would be indistinguishable from removing sign-in.
    [TestMethod]
    public async Task AnActiveAccountIsUnaffected()
    {
        Assert.IsTrue(await Manager().CanSignInAsync(Account(UserStatus.Active)));
    }

    // Why: the refusal this class already carried, kept under test now that a second one shares the hook.
    // A machine authenticates as an OAuth client; no sign-in path should ever open for it, whatever its status.
    [TestMethod]
    public async Task AServiceAccountIsStillRefused()
    {
        Assert.IsFalse(await Manager().CanSignInAsync(Account(UserStatus.Active, AccountType.Service)));
    }
}

/// <summary>
/// The store the sign-in guard needs, which is almost none of one.
/// </summary>
/// <remarks>
/// Separate from <c>FakeUserStore</c> because that one is shaped for the <c>UserManager</c> guards and throws
/// on everything else by design. <c>CanSignInAsync</c> touches the store only through the base class's
/// confirmation check, so what is needed here is the identifier and the address.
/// </remarks>
internal sealed class SignInFakeUserStore : IUserStore<ApplicationUser>, IUserEmailStore<ApplicationUser>
{
    public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Id.ToString());

    public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.UserName);

    public Task<bool> GetEmailConfirmedAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.EmailConfirmed);

    public Task<string?> GetEmailAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Email);

    public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken cancellationToken)
    {
        user.UserName = userName;
        return Task.CompletedTask;
    }

    public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.NormalizedUserName);

    public Task SetNormalizedUserNameAsync(
        ApplicationUser user, string? normalizedName, CancellationToken cancellationToken)
    {
        user.NormalizedUserName = normalizedName;
        return Task.CompletedTask;
    }

    // Not reached. Throwing rather than returning a default, so a test that starts depending on one of them
    // fails loudly instead of quietly asserting against a fake's guess.
    public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SetEmailAsync(ApplicationUser user, string? email, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SetEmailConfirmedAsync(ApplicationUser user, bool confirmed, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ApplicationUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<string?> GetNormalizedEmailAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SetNormalizedEmailAsync(
        ApplicationUser user, string? normalizedEmail, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Dispose() { }
}
