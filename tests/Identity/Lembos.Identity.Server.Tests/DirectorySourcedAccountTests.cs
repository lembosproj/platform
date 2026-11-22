using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// What an account governed by an external directory may not do to itself.
/// </summary>
/// <remarks>
/// Both refusals protect the same thing: that removing someone from the directory removes their access. An
/// account that can shed its external login, or acquire a password, outlives the membership that justified
/// it — and the person who arranges either keeps working after they leave.
/// <para>
/// Tested on the <see cref="UserManager{TUser}"/> rather than through a page, because that is where the
/// guard lives and the whole point of putting it there is that a page cannot go around it.
/// </para>
/// </remarks>
[TestClass]
public class DirectorySourcedAccountTests
{
    private static DirectorySourcedUserManager Manager(FakeUserStore store) =>
        new(
            store,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            [],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            new ServiceCollection().BuildServiceProvider(),
            NullLogger<UserManager<ApplicationUser>>.Instance);

    private static ApplicationUser Account(string? directoryProvider) => new()
    {
        Id = Guid.CreateVersion7(),
        DisplayName = "Ada Lovelace",
        UserName = "ada",
        Email = "ada@directory.test",
        DirectoryProvider = directoryProvider
    };

    // Why: (LoginProvider, ProviderKey) is the only thing tying a directory member to this account. Unlinking
    // it makes the next sync provision a duplicate, archive the orphaned original as a leaver, and leave the
    // person holding whatever credential remains in between — three failures from one click, none of them
    // what the person clicking intended.
    [TestMethod]
    public async Task TheDirectorysOwnLoginCannotBeUnlinked()
    {
        var store = new FakeUserStore();
        var account = Account("GitHub");

        var result = await Manager(store).RemoveLoginAsync(account, "GitHub", "12345");

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("DirectoryLoginRequired", result.Errors.Single().Code);
        Assert.AreEqual(0, store.RemovedLogins, "The store was asked to remove the login anyway.");
    }

    // Why: the guard has to be narrow, or it becomes a rule about something it has no stake in. A second
    // provider the user attached for their own convenience is theirs to detach; only the login the directory
    // identifies them by is load-bearing.
    [TestMethod]
    public async Task AnUnrelatedExternalLoginCanStillBeUnlinked()
    {
        var store = new FakeUserStore();
        var account = Account("GitHub");

        var result = await Manager(store).RemoveLoginAsync(account, "Google", "67890");

        Assert.IsTrue(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Description)));
        Assert.AreEqual(1, store.RemovedLogins);
    }

    // Why: a locally-managed account is the other mode, and it must be untouched. A guard that refused for
    // everybody would be indistinguishable from removing the feature.
    [TestMethod]
    public async Task ALocallyManagedAccountIsUnaffected()
    {
        var store = new FakeUserStore();
        var account = Account(directoryProvider: null);

        var result = await Manager(store).RemoveLoginAsync(account, "GitHub", "12345");

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(1, store.RemovedLogins);
    }

    // Why: THE test for the deprovisioning story. If a directory-sourced account can hold a password,
    // removing someone from the organisation stops removing their access.
    //
    // It happens to be impossible today for an unrelated reason — these accounts are created with no
    // password, and GitHub supplies a users.noreply.github.com address that accepts no mail, so a reset link
    // goes nowhere. That is an accident of one provider's address format, and it stops protecting anything
    // the moment a directory supplies real addresses. This is the part that does not depend on that accident.
    [TestMethod]
    public async Task ADirectorySourcedAccountCannotBeGivenAPassword()
    {
        var manager = Manager(new FakeUserStore());
        var account = Account("GitHub");

        foreach (var (path, result) in new (string, IdentityResult)[]
                 {
                     ("AddPassword", await manager.AddPasswordAsync(account, "N0t-A-Real-Password!")),
                     ("ResetPassword", await manager.ResetPasswordAsync(account, "token", "N0t-A-Real-Password!")),
                     ("ChangePassword", await manager.ChangePasswordAsync(account, "old", "N0t-A-Real-Password!"))
                 })
        {
            Assert.IsFalse(result.Succeeded, $"{path} set a password on a directory-sourced account.");
            Assert.AreEqual("DirectoryManagedAccount", result.Errors.Single().Code, path);
        }
    }

    // Why: the account page hides the authenticator sheet from these accounts, and a page is a courtesy. A
    // second factor enrolled here would never be asked for — the provider's sign-in bypasses it — so the
    // account would show a protection it does not have.
    [TestMethod]
    public async Task ADirectorySourcedAccountCannotTurnOnASecondFactor()
    {
        var result = await Manager(new FakeUserStore()).SetTwoFactorEnabledAsync(Account("GitHub"), true);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("DirectoryManagedAccount", result.Errors.Single().Code);
    }
}

/// <summary>
/// The smallest store the guards need.
/// </summary>
/// <remarks>
/// A fake rather than a database, because these are decisions about one account in memory — every dependency
/// beyond the store exists to satisfy the base constructor. It counts what reached it, which is how the tests
/// tell "refused" apart from "refused and did it anyway".
/// </remarks>
internal sealed class FakeUserStore : IUserStore<ApplicationUser>, IUserLoginStore<ApplicationUser>,
    IUserPasswordStore<ApplicationUser>, IUserSecurityStampStore<ApplicationUser>
{
    public int RemovedLogins { get; private set; }

    public Task RemoveLoginAsync(
        ApplicationUser user, string loginProvider, string providerKey, CancellationToken cancellationToken)
    {
        RemovedLogins++;
        return Task.CompletedTask;
    }

    public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(IdentityResult.Success);

    public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Id.ToString());

    public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.UserName);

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

    public Task SetPasswordHashAsync(
        ApplicationUser user, string? passwordHash, CancellationToken cancellationToken)
    {
        user.PasswordHash = passwordHash;
        return Task.CompletedTask;
    }

    public Task<string?> GetPasswordHashAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.PasswordHash);

    public Task<bool> HasPasswordAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.PasswordHash is not null);

    public Task SetSecurityStampAsync(ApplicationUser user, string stamp, CancellationToken cancellationToken)
    {
        user.SecurityStamp = stamp;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecurityStampAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.SecurityStamp);

    // Not reached by these tests. Throwing rather than returning a default, so a test that starts depending
    // on one of them fails loudly instead of quietly asserting against a fake's guess.
    public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task AddLoginAsync(ApplicationUser user, UserLoginInfo login, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IList<UserLoginInfo>> GetLoginsAsync(ApplicationUser user, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ApplicationUser?> FindByLoginAsync(
        string loginProvider, string providerKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Dispose()
    {
    }
}
