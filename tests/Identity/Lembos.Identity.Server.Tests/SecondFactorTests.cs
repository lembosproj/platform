using System.Buffers.Binary;
using System.Security.Claims;
using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Components.Pages.Account;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// An authenticator as a password account's second factor: enrolling, signing in with it, and the rule that an
/// administrator must have one.
/// </summary>
/// <remarks>
/// The framework's own managers over a real store, with this server's sign-in and user managers in front of
/// them, because what is under test is how they combine: the lockout budget a code shares with a password, the
/// cookie a password is parked in, the administrator rule riding on <c>IsTwoFactorEnabledAsync</c>. Only the
/// browser is a fake — a cookie jar keyed by scheme, kept across "requests" the way a browser keeps its cookies.
/// <para>
/// Codes are computed here from the key, as an authenticator app would: the framework's provider only checks
/// them.
/// </para>
/// </remarks>
[TestClass]
public class SecondFactorTests
{
    private const string Password = "Correct-Horse-9";

    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;
    private TestBrowser _browser = null!;

    [TestCleanup]
    public void Teardown()
    {
        _services?.Dispose();
        _connection?.Dispose();
    }

    // Why: the code is the whole proof that the person holds the key. An enrolment that accepted any six digits
    // would turn the second factor on for an authenticator nobody set up, and lock its owner out at the next
    // sign-in.
    [TestMethod]
    public async Task Enrolment_TurnsOnOnlyForTheCurrentCode()
    {
        // Given
        Start();
        var ada = await PersonAsync("ada@lembos.test");

        // When — a wrong code, then the right one
        var key = await InRequest(async services => await services.GetRequiredService<AuthenticatorEnrolment>().KeyAsync(await Reload(services, ada)));
        var refused = await InRequest(async services =>
            await services.GetRequiredService<AuthenticatorEnrolment>().ConfirmAsync(await Reload(services, ada), WrongCode(key)));
        var stillOff = await InRequest(async services =>
            await Users(services).GetTwoFactorEnabledAsync(await Reload(services, ada)));
        var accepted = await InRequest(async services =>
            await services.GetRequiredService<AuthenticatorEnrolment>().ConfirmAsync(await Reload(services, ada), CodeFor(key)));

        // Then
        Assert.IsFalse(refused.Succeeded);
        Assert.IsFalse(stillOff, "A wrong code turned the second factor on.");
        Assert.IsTrue(accepted.Succeeded, accepted.Error);
        Assert.HasCount(AuthenticatorEnrolment.RecoveryCodeCount, accepted.RecoveryCodes);
        Assert.IsTrue(await InRequest(async services => await Users(services).GetTwoFactorEnabledAsync(await Reload(services, ada))));
    }

    // Why: a person types the key from the screen into an app that groups and lower-cases it, and scans the
    // URI everywhere else; both have to name the same secret, and the label has to say whose it is.
    [TestMethod]
    public async Task TheKeyIsOfferedAsTheUriTheAppsReadAndAsGroupedText()
    {
        // Given
        Start();
        var ada = await PersonAsync("ada@lembos.test");

        // When
        var key = await InRequest(async services => await services.GetRequiredService<AuthenticatorEnrolment>().KeyAsync(await Reload(services, ada)));

        // Then
        var secret = Secret(key);
        StringAssert.StartsWith(key.Uri, "otpauth://totp/Lembos:ada%40lembos.test?");
        Assert.Contains($"secret={secret}", key.Uri);
        Assert.Contains("issuer=Lembos", key.Uri);
        Assert.AreEqual(secret.ToLowerInvariant(), key.SharedKey.Replace(" ", ""));
    }

    // Why: the step's reason to exist. A password alone must open nothing for an enrolled account — no session —
    // and the code must open it, as a session marked as two factors.
    [TestMethod]
    public async Task SignIn_WithAPassword_IsHeldForTheCode_ThenTheCodeAdmits()
    {
        // Given
        Start();
        var (ada, key, _) = await EnrolledAsync("ada@lembos.test");

        // When
        var password = await SignInWithPasswordAsync(ada);

        // Then — held, not signed in
        Assert.IsTrue(password.RequiresTwoFactor);
        Assert.IsFalse(_browser.Holds(IdentityConstants.ApplicationScheme), "The password alone issued a session.");

        // When
        var code = await InRequest(services =>
            SignIns(services).TwoFactorAuthenticatorSignInAsync(CodeFor(key), isPersistent: false, rememberClient: false));

        // Then
        Assert.IsTrue(code.Succeeded);
        Assert.AreEqual("mfa", _browser.Session(IdentityConstants.ApplicationScheme)?.FindFirstValue("amr"));
    }

    // Why: a recovery code is the way back in after losing the phone, and it must work exactly once. One that
    // could be replayed would be a second password written on paper.
    [TestMethod]
    public async Task SignIn_WithARecoveryCode_AdmitsOnceAndIsSpent()
    {
        // Given
        Start();
        var (ada, _, recoveryCodes) = await EnrolledAsync("ada@lembos.test");
        var typed = recoveryCodes[0].ToLowerInvariant().Replace("-", " ");

        // When — typed the way a person types it
        await SignInWithPasswordAsync(ada);
        var first = await InRequest(services =>
            SignIns(services).TwoFactorRecoveryCodeSignInAsync(AuthenticatorEnrolment.RecoveryCode(typed)));

        _browser.Clear();
        await SignInWithPasswordAsync(ada);
        var again = await InRequest(services =>
            SignIns(services).TwoFactorRecoveryCodeSignInAsync(AuthenticatorEnrolment.RecoveryCode(typed)));

        // Then
        Assert.IsTrue(first.Succeeded);
        Assert.IsFalse(again.Succeeded, "A recovery code admitted twice.");
        Assert.AreEqual(AuthenticatorEnrolment.RecoveryCodeCount - 1,
            await InRequest(async services => await Users(services).CountRecoveryCodesAsync(await Reload(services, ada))));
    }

    // Why: "remember this browser" must spare that browser and no other. A remembered sign-in that leaked to a
    // second browser would make the second factor a one-time event for the account rather than per device.
    [TestMethod]
    public async Task ARememberedBrowserIsNotAskedAgain_AnotherBrowserIs()
    {
        // Given
        Start();
        var (ada, key, _) = await EnrolledAsync("ada@lembos.test");

        await SignInWithPasswordAsync(ada);
        await InRequest(services =>
            SignIns(services).TwoFactorAuthenticatorSignInAsync(CodeFor(key), isPersistent: false, rememberClient: true));

        // When — the session ends, the browser keeps its remembering cookie
        _browser.EndSession();
        var remembered = await SignInWithPasswordAsync(ada);

        var elsewhere = new TestBrowser();
        _browser = elsewhere;
        var other = await SignInWithPasswordAsync(ada);

        // Then
        Assert.IsTrue(remembered.Succeeded, "The remembered browser was asked for a code.");
        Assert.IsTrue(other.RequiresTwoFactor, "A browser that was never remembered skipped the code.");
    }

    // Why: a code is a credential, and guessing one must cost what guessing a password costs — from the same
    // budget, so splitting a guessing run between the two boxes buys nothing.
    [TestMethod]
    public async Task WrongCodesLockTheAccountOutAsWrongPasswordsWould()
    {
        // Given — three failures allowed, an enrolled account and a password-only one
        Start(maxFailedAttempts: 3);
        var (ada, key, _) = await EnrolledAsync("ada@lembos.test");
        var bob = await PersonAsync("bob@lembos.test");

        // When — three wrong codes after the right password
        await SignInWithPasswordAsync(ada);
        SignInResult last = SignInResult.Failed;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            last = await InRequest(services =>
                SignIns(services).TwoFactorAuthenticatorSignInAsync(WrongCode(key), isPersistent: false, rememberClient: false));
        }

        // ...and three wrong passwords
        SignInResult lastPassword = SignInResult.Failed;
        for (var attempt = 0; attempt < 3; attempt++)
            lastPassword = await SignInWithPasswordAsync(bob, "Not-The-Password-1");

        // Then — the same outcome after the same number of attempts
        Assert.IsTrue(last.IsLockedOut, "Three wrong codes did not lock the account out.");
        Assert.IsTrue(lastPassword.IsLockedOut, "The baseline did not hold: three wrong passwords did not lock out.");

        // And the right code does not get round it.
        var after = await InRequest(services =>
            SignIns(services).TwoFactorAuthenticatorSignInAsync(CodeFor(key), isPersistent: false, rememberClient: false));
        Assert.IsTrue(after.IsLockedOut);
    }

    // Why: an unattended, signed-in browser is the case a second factor exists for. If the sheet could switch it
    // off without a code, the protection would last exactly until somebody found a laptop left open.
    [TestMethod]
    public async Task TurningItOff_NeedsACurrentCodeOrARecoveryCode()
    {
        // Given
        Start();
        var (ada, key, _) = await EnrolledAsync("ada@lembos.test");
        var (bob, _, bobsCodes) = await EnrolledAsync("bob@lembos.test");

        // When
        var refused = await TurnOffAsync(ada, WrongCode(key));
        var withCode = await TurnOffAsync(ada, CodeFor(key));
        var withRecovery = await TurnOffAsync(bob, bobsCodes[3]);

        // Then
        Assert.IsFalse(refused.Succeeded);
        Assert.IsTrue(withCode.Succeeded, withCode.Error);
        Assert.IsTrue(withRecovery.Succeeded, withRecovery.Error);

        var newKey = await InRequest(async services => await Users(services).GetAuthenticatorKeyAsync(await Reload(services, ada)));
        Assert.AreNotEqual(Secret(key), newKey, "The old key survived: the entry left in the app would match again.");
        Assert.AreEqual(0, await InRequest(async services => await Users(services).CountRecoveryCodesAsync(await Reload(services, ada))));
        Assert.IsTrue((await SignInWithPasswordAsync(ada)).Succeeded, "Turned off, the password should be enough again.");
    }

    // Why: the rule itself. An administrator without an authenticator gets no session from a password — the
    // framework parks it in the two-factor cookie, which is all enrolment can be reached from — and once they
    // have enrolled, their password admits them with a code like anybody else's.
    [TestMethod]
    public async Task TheAdministratorRule_SendsAnAdministratorToEnrolment_ThenAdmits()
    {
        // Given
        Start(administratorsNeedSecondFactor: true);
        var admin = await PersonAsync("admin@lembos.test", BuiltInRoles.AdministratorName);
        var person = await PersonAsync("ada@lembos.test");

        // When
        var held = await SignInWithPasswordAsync(admin);

        // Then — no session, and the pending account is the administrator, owed enrolment
        Assert.IsTrue(held.RequiresTwoFactor);
        Assert.IsFalse(_browser.Holds(IdentityConstants.ApplicationScheme));
        var pending = await InRequest(services => SignIns(services).GetTwoFactorAuthenticationUserAsync());
        Assert.AreEqual(admin.Id, pending?.Id);
        Assert.IsTrue(await InRequest(async services =>
            await services.GetRequiredService<AdministratorSecondFactor>().MustEnrolAsync(Users(services), await Reload(services, admin))));

        // ...and the password grant's question says no as well.
        Assert.IsTrue(await InRequest(async services => await SignIns(services).IsTwoFactorEnabledAsync(await Reload(services, admin))));

        // ...while somebody who is not an administrator is admitted by a password.
        _browser.Clear();
        Assert.IsTrue((await SignInWithPasswordAsync(person)).Succeeded);

        // When — the administrator enrols, then signs in again
        var key = await InRequest(async services =>
            await services.GetRequiredService<AuthenticatorEnrolment>().KeyAsync(await Reload(services, admin)));
        var enrolled = await InRequest(async services =>
            await services.GetRequiredService<AuthenticatorEnrolment>().ConfirmAsync(await Reload(services, admin), CodeFor(key)));

        _browser.Clear();
        var password = await SignInWithPasswordAsync(admin);
        var code = await InRequest(services =>
            SignIns(services).TwoFactorAuthenticatorSignInAsync(CodeFor(key), isPersistent: false, rememberClient: false));

        // Then
        Assert.IsTrue(enrolled.Succeeded, enrolled.Error);
        Assert.IsTrue(password.RequiresTwoFactor);
        Assert.IsTrue(code.Succeeded, "The enrolled administrator was not admitted by their code.");
    }

    // Why: off is off. Outside the rule an administrator is a person like any other, which is what Development
    // and an installation that turns the rule off both depend on.
    [TestMethod]
    public async Task WithoutTheRule_AnAdministratorsPasswordAdmitsThem()
    {
        // Given
        Start(administratorsNeedSecondFactor: false);
        var admin = await PersonAsync("admin@lembos.test", BuiltInRoles.AdministratorName);

        // When
        var result = await SignInWithPasswordAsync(admin);

        // Then
        Assert.IsTrue(result.Succeeded);
    }

    // Why: turning it off has to stay possible under the rule — it is how an administrator who lost their phone
    // moves to a new one — and the rule has to meet them again at the next password sign-in rather than let
    // the password through because the flag happens to be off now.
    [TestMethod]
    public async Task UnderTheRule_AnAdministratorWhoTurnsItOffIsSentToEnrolAgain()
    {
        // Given
        Start(administratorsNeedSecondFactor: true);
        var admin = await PersonAsync("admin@lembos.test", BuiltInRoles.AdministratorName);
        var key = await InRequest(async services =>
            await services.GetRequiredService<AuthenticatorEnrolment>().KeyAsync(await Reload(services, admin)));
        var enrolled = await InRequest(async services =>
            await services.GetRequiredService<AuthenticatorEnrolment>().ConfirmAsync(await Reload(services, admin), CodeFor(key)));

        // When
        var turnedOff = await TurnOffAsync(admin, enrolled.RecoveryCodes[0]);
        var next = await SignInWithPasswordAsync(admin);

        // Then
        Assert.IsTrue(turnedOff.Succeeded, turnedOff.Error);
        Assert.IsTrue(next.RequiresTwoFactor, "The administrator's password admitted them once the authenticator was off.");
        Assert.IsFalse(_browser.Holds(IdentityConstants.ApplicationScheme));
        Assert.IsTrue(await InRequest(async services =>
            await services.GetRequiredService<AdministratorSecondFactor>().MustEnrolAsync(Users(services), await Reload(services, admin))));
    }

    // Why: a provider linked to a locally managed account is a second way in, not a second factor. If its
    // sign-in skipped the code, whoever held the linked provider account would get past the authenticator the
    // account's owner enrolled — and an administrator past the rule — by signing in through the side door.
    [TestMethod]
    public async Task ExternalSignIn_ToALocalAccount_IsHeldForTheCode_ThenTheCodeAdmits()
    {
        // Given
        Start();
        var (ada, key, _) = await EnrolledAsync("ada@lembos.test");
        await LinkAsync(ada, "GitHub", "1001");

        // When
        var held = await ExternalSignInAsync("GitHub", "1001");

        // Then
        Assert.IsTrue(held.RequiresTwoFactor, "The provider's sign-in skipped the enrolled second factor.");
        Assert.IsFalse(_browser.Holds(IdentityConstants.ApplicationScheme));

        var code = await InRequest(services =>
            SignIns(services).TwoFactorAuthenticatorSignInAsync(CodeFor(key), isPersistent: false, rememberClient: false));
        Assert.IsTrue(code.Succeeded);
    }

    // Why: the rule is about the account, not about which box the person typed into. An administrator without an
    // authenticator who links GitHub must meet enrolment there as they would after their password.
    [TestMethod]
    public async Task ExternalSignIn_ForAnAdministratorWithoutOne_IsHeldForEnrolment()
    {
        // Given
        Start(administratorsNeedSecondFactor: true);
        var admin = await PersonAsync("admin@lembos.test", BuiltInRoles.AdministratorName);
        await LinkAsync(admin, "GitHub", "1002");

        // When
        var held = await ExternalSignInAsync("GitHub", "1002");

        // Then
        Assert.IsTrue(held.RequiresTwoFactor);
        Assert.IsFalse(_browser.Holds(IdentityConstants.ApplicationScheme));
        Assert.IsTrue(await InRequest(async services =>
            await services.GetRequiredService<AdministratorSecondFactor>().MustEnrolAsync(Users(services), await Reload(services, admin))));
    }

    // Why: the other half of the same decision. A directory's people prove themselves to their provider, which
    // this server never sees and they cannot enrol beside; holding them for a code here would lock out every
    // administrator a directory confers.
    [TestMethod]
    public async Task ExternalSignIn_ToADirectorySourcedAccount_IsTheProvidersConcern()
    {
        // Given
        Start(administratorsNeedSecondFactor: true);
        var member = await DirectoryMemberAsync("dev@lembos.test", "GitHub", "1003", BuiltInRoles.AdministratorName);

        // When
        var result = await ExternalSignInAsync("GitHub", "1003");

        // Then
        Assert.IsTrue(SignInCompletion.ExternalSignInBypassesSecondFactor(member));
        Assert.IsTrue(result.Succeeded, "A directory-sourced administrator was held for a second factor it cannot have.");
    }

    // ── The host ──

    private void Start(bool administratorsNeedSecondFactor = false, int maxFailedAttempts = 5)
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _browser = new TestBrowser();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection));

        // The schemes the sign-in manager asks about, and a browser in place of the cookie handlers.
        services.AddAuthentication().AddIdentityCookies();
        services.AddScoped<IAuthenticationService>(_ => _browser);

        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.SignIn.RequireConfirmedAccount = true;
                options.Lockout.MaxFailedAccessAttempts = maxFailedAttempts;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddUserManager<DirectorySourcedUserManager>()
            .AddSignInManager<ServiceAccountSignInManager>()
            .AddDefaultTokenProviders();

        services.AddSingleton(new AdministratorSecondFactor(administratorsNeedSecondFactor));
        services.AddSingleton(Options.Create(new IdentityServerConfig()));
        services.AddScoped<AuthenticatorEnrolment>();
        services.AddScoped<BrowserSessions>();
        services.AddMemoryCache();

        _services = services.BuildServiceProvider();

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreated();
    }

    /// <summary>
    /// One request: a scope of its own, as ASP.NET Core gives each one, against the browser's cookies.
    /// </summary>
    private async Task<T> InRequest<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = _services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };

        try
        {
            return await work(scope.ServiceProvider);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private async Task<ApplicationUser> PersonAsync(string email, string? role = null)
    {
        return await InRequest(async services =>
        {
            var users = Users(services);
            var person = new ApplicationUser
            {
                Id = Guid.CreateVersion7(),
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = email,
                Status = UserStatus.Active,
                Type = AccountType.Human
            };

            var created = await users.CreateAsync(person, Password);
            Assert.IsTrue(created.Succeeded, string.Join("; ", created.Errors.Select(error => error.Description)));

            if (role is not null)
            {
                var roles = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                if (!await roles.RoleExistsAsync(role))
                    await roles.CreateAsync(new IdentityRole<Guid>(role));

                await users.AddToRoleAsync(person, role);
            }

            return person;
        });
    }

    private async Task<(ApplicationUser Person, AuthenticatorKey Key, IReadOnlyList<string> RecoveryCodes)> EnrolledAsync(string email)
    {
        var person = await PersonAsync(email);
        var key = await InRequest(async services => await services.GetRequiredService<AuthenticatorEnrolment>().KeyAsync(await Reload(services, person)));
        var confirmed = await InRequest(async services =>
            await services.GetRequiredService<AuthenticatorEnrolment>().ConfirmAsync(await Reload(services, person), CodeFor(key)));

        Assert.IsTrue(confirmed.Succeeded, confirmed.Error);
        return (person, key, confirmed.RecoveryCodes);
    }

    private Task LinkAsync(ApplicationUser person, string provider, string key) =>
        InRequest(async services =>
        {
            var linked = await Users(services).AddLoginAsync(await Reload(services, person), new UserLoginInfo(provider, key, provider));
            Assert.IsTrue(linked.Succeeded, string.Join("; ", linked.Errors.Select(error => error.Description)));
            return linked;
        });

    /// <summary>A provider's sign-in, deciding the bypass the way the external sign-in page does.</summary>
    private Task<SignInResult> ExternalSignInAsync(string provider, string key) =>
        InRequest(async services =>
        {
            var linked = await Users(services).FindByLoginAsync(provider, key);
            return await SignIns(services).ExternalLoginSignInAsync(provider, key, isPersistent: false,
                bypassTwoFactor: SignInCompletion.ExternalSignInBypassesSecondFactor(linked));
        });

    private async Task<ApplicationUser> DirectoryMemberAsync(string email, string provider, string key, string role)
    {
        return await InRequest(async services =>
        {
            var users = Users(services);
            var member = new ApplicationUser
            {
                Id = Guid.CreateVersion7(),
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = email,
                Status = UserStatus.Active,
                Type = AccountType.Human,
                DirectoryProvider = provider
            };

            Assert.IsTrue((await users.CreateAsync(member)).Succeeded);
            Assert.IsTrue((await users.AddLoginAsync(member, new UserLoginInfo(provider, key, provider))).Succeeded);

            var roles = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole<Guid>(role));
            await users.AddToRoleAsync(member, role);

            return member;
        });
    }

    private Task<SignInResult> SignInWithPasswordAsync(ApplicationUser person, string password = Password) =>
        InRequest(services => SignIns(services).PasswordSignInAsync(person.UserName!, password, false, lockoutOnFailure: true));

    private Task<SecondFactorChange> TurnOffAsync(ApplicationUser person, string code) =>
        InRequest(async services =>
            await services.GetRequiredService<AuthenticatorEnrolment>().TurnOffAsync(await Reload(services, person), code));

    private static UserManager<ApplicationUser> Users(IServiceProvider services) =>
        services.GetRequiredService<UserManager<ApplicationUser>>();

    private static SignInManager<ApplicationUser> SignIns(IServiceProvider services) =>
        services.GetRequiredService<SignInManager<ApplicationUser>>();

    private static async Task<ApplicationUser> Reload(IServiceProvider services, ApplicationUser person) =>
        await Users(services).FindByIdAsync(person.Id.ToString()) ?? throw new AssertFailedException("The account is gone.");

    // ── The authenticator app ──

    private static string Secret(AuthenticatorKey key) =>
        System.Web.HttpUtility.ParseQueryString(new Uri(key.Uri).Query)["secret"]!;

    /// <summary>The code an authenticator app shows now for this key: RFC 6238, SHA-1, 30 seconds, six digits.</summary>
    private static string CodeFor(AuthenticatorKey key, long stepOffset = 0)
    {
        var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30 + stepOffset;
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);

        var hash = HMACSHA1.HashData(FromBase32(Secret(key)), counter);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];

        return (binary % 1_000_000).ToString("D6");
    }

    /// <summary>Six digits the framework will not accept: none of the codes in the window it checks.</summary>
    private static string WrongCode(AuthenticatorKey key)
    {
        var window = Enumerable.Range(-2, 5).Select(offset => CodeFor(key, offset)).ToHashSet();
        return Enumerable.Range(0, 1_000_000).Select(value => value.ToString("D6")).First(code => !window.Contains(code));
    }

    private static byte[] FromBase32(string text)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;

        foreach (var character in text.TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | alphabet.IndexOf(character);
            bits += 5;
            if (bits < 8) continue;

            bits -= 8;
            bytes.Add((byte)(buffer >> bits));
            buffer &= (1 << bits) - 1;
        }

        return [.. bytes];
    }
}
