using System.Security.Claims;
using System.Text.Json;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Where a person is signed in — which browsers, and what each has opened — and signing them out of one browser, or
/// every browser but this one.
/// </summary>
/// <remarks>
/// Against OpenIddict's own store and this server's browser sessions on a real database, because a session here is
/// nothing but rows: which ones count, and what signing out leaves behind, are questions about the store. Sign-ins go
/// through the sign-in manager itself, with a cookie jar standing in for each browser.
/// </remarks>
[TestClass]
public class SignedInSessionsTests
{
    private const string Chrome =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0 Safari/537.36";

    private const string Firefox = "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0";

    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;
    private TestBrowser _browser = null!;

    [TestInitialize]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _browser = new TestBrowser();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection).UseOpenIddict());
        services.AddOpenIddict().AddCore(options => options.UseEntityFrameworkCore().UseDbContext<ApplicationDbContext>());

        services.AddAuthentication().AddIdentityCookies();
        services.AddScoped<IAuthenticationService>(_ => _browser);

        services.AddIdentityCore<ApplicationUser>(options => options.SignIn.RequireConfirmedAccount = true)
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddUserManager<DirectorySourcedUserManager>()
            .AddSignInManager<ServiceAccountSignInManager>()
            .AddDefaultTokenProviders();

        services.AddSingleton(new AdministratorSecondFactor(required: false));
        services.AddScoped<BrowserSessions>();
        services.AddScoped<SignedInSessions>();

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

    // Why: the cookie was the only record of a browser's sign-in, so nothing could list a browser or end just one.
    // Every sign-in has to start a session the cookie names, a refresh must not start a second one for the same
    // browser, and signing out has to end it rather than only drop the cookie.
    [TestMethod]
    public async Task ASignInStartsABrowserSession_ARefreshKeepsIt_AndSigningOutEndsIt()
    {
        // Given
        var ada = await PersonAsync("ada@lembos.test");

        // When
        await SignInAsync(ada, Chrome);
        var session = ServiceAccountSignInManager.SessionId(_browser.Session(IdentityConstants.ApplicationScheme));
        await InRequest(async services =>
        {
            await SignIns(services).RefreshSignInAsync(await Reload(services, ada));
            return true;
        });

        // Then — one session, described, and kept by the refresh
        Assert.IsNotNull(session);
        Assert.AreEqual(session, ServiceAccountSignInManager.SessionId(_browser.Session(IdentityConstants.ApplicationScheme)));
        var live = await InRequest(async services => await Browsers(services).LiveForAsync(ada.Id));
        Assert.HasCount(1, live);
        Assert.AreEqual("Password", live[0].Method);
        Assert.AreEqual("Chrome", BrowserDescription.BrowserOf(live[0].UserAgent));
        Assert.AreEqual("macOS", BrowserDescription.SystemOf(live[0].UserAgent));

        // When — signed out
        await InRequest(async services =>
        {
            await SignIns(services).SignOutAsync();
            return true;
        });

        // Then
        Assert.IsNull(await InRequest(async services => await Browsers(services).FindLiveAsync(session)));
    }

    // Why: the list is what a person reads to decide what to sign out. Single sign-on makes the browser the session, so
    // each browser is listed once, the one reading it first and marked, with every application it opened — Temporal's
    // UI included, which keeps no refresh token and so was missing from a list built from tokens alone — and tokens
    // from before browsers were recorded shown for what they are rather than hidden or misattributed.
    [TestMethod]
    public async Task ListsEachBrowserOnce_WithEveryApplicationItOpened()
    {
        // Given — Chrome in the Portal and Temporal, Firefox in the Portal, plus a token from before
        var ada = await PersonAsync("ada@lembos.test");
        var portal = await ApplicationAsync("portal", "Lembos Portal");
        var temporal = await ApplicationAsync("temporal-ui", "Temporal");

        var chrome = await SignInAsync(ada, Chrome);
        var firefox = await SignInAsync(ada, Firefox);
        await TokenAsync(ada, portal, minutesAgo: 1, authorization: await AuthorizationAsync(ada, portal, chrome));
        await AuthorizationAsync(ada, temporal, chrome);
        await TokenAsync(ada, portal, minutesAgo: 20, authorization: await AuthorizationAsync(ada, portal, firefox));
        await TokenAsync(ada, portal, minutesAgo: 60);
        await TokenAsync(ada, temporal, minutesAgo: 1, status: OpenIddictConstants.Statuses.Redeemed);

        // When
        var listed = await InRequest(async services =>
            await Sessions(services).ListAsync(await Reload(services, ada), currentSession: chrome));

        // Then — each browser once, this one first and marked, the old token last as an unrecorded browser
        Assert.AreSequenceEqual([chrome, firefox, null], listed.Select(browser => browser.SessionId).ToList());
        Assert.IsTrue(listed[0].IsCurrent);
        Assert.AreEqual("Firefox on Linux", listed[1].Name);
        Assert.AreEqual("icons/devicons/linux.svg", listed[1].SystemIcon);
        Assert.AreEqual("Unrecorded browser", listed[2].Browser);

        // ...each with what it opened, and nothing a redeemed token says
        Assert.AreSequenceEqual(["portal", "temporal-ui"], listed[0].Applications.Select(application => application.ClientId).ToList());
        Assert.AreSequenceEqual(["portal"], listed[1].Applications.Select(application => application.ClientId).ToList());
        Assert.AreSequenceEqual(["portal"], listed[2].Applications.Select(application => application.ClientId).ToList());
    }

    // Why: an iPhone's and an iPad's user agents also say "Mac OS X", so asked in the wrong order every phone would be
    // listed as a Mac — the one thing a person reading the list for a lost phone needs to tell apart.
    [TestMethod]
    [DataRow("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1", "Safari", "iPhone")]
    [DataRow("Mozilla/5.0 (iPad; CPU OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1", "Safari", "iPad")]
    [DataRow("Mozilla/5.0 (Linux; Android 15; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0 Mobile Safari/537.36", "Chrome", "Android")]
    [DataRow("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0 Safari/537.36 Edg/141.0", "Edge", "Windows")]
    [DataRow(Chrome, "Chrome", "macOS")]
    public void NamesTheBrowserAndTheSystem_PhonesBeforeMacs(string userAgent, string browser, string system)
    {
        Assert.AreEqual(browser, BrowserDescription.BrowserOf(userAgent));
        Assert.AreEqual(system, BrowserDescription.SystemOf(userAgent));
        Assert.IsNotNull(BrowserDescription.SystemIconOf(userAgent));
    }

    // Why: the reason for recording browsers at all. Signing one out has to end exactly that one — its sign-in here
    // and what its applications hold — and leave the person's other browsers signed in.
    [TestMethod]
    public async Task SigningOutABrowser_EndsItAndItsApplications_AndLeavesTheOthers()
    {
        // Given
        var ada = await PersonAsync("ada@lembos.test");
        var portal = await ApplicationAsync("portal", "Lembos Portal");
        var chrome = await SignInAsync(ada, Chrome);
        var firefox = await SignInAsync(ada, Firefox);
        var chromeAuthorization = await AuthorizationAsync(ada, portal, chrome);
        var firefoxAuthorization = await AuthorizationAsync(ada, portal, firefox);
        await TokenAsync(ada, portal, minutesAgo: 1, authorization: chromeAuthorization);
        await TokenAsync(ada, portal, minutesAgo: 1, authorization: firefoxAuthorization);

        // When
        var ended = await InRequest(async services =>
            await Sessions(services).SignOutBrowserAsync(await Reload(services, ada), firefox));

        // Then — Firefox is gone, its cookie refused and its tokens revoked; Chrome is untouched
        Assert.IsTrue(ended);
        Assert.IsFalse(await InRequest(services => Browsers(services).AcceptAsync(firefox)));
        Assert.IsTrue(await InRequest(services => Browsers(services).AcceptAsync(chrome)));
        Assert.AreEqual(0, await ValidTokensAsync(ada, firefoxAuthorization));
        Assert.AreEqual(1, await ValidTokensAsync(ada, chromeAuthorization));

        var listed = await InRequest(async services => await Sessions(services).ListAsync(await Reload(services, ada), chrome));
        Assert.AreSequenceEqual([chrome], listed.Select(browser => browser.SessionId).ToList());
    }

    // Why: single sign-on makes one sign-out of every application. Signing out here — or of the Portal, which ends at
    // this server's end-session endpoint — ended only the browser's session, so the other applications it had opened
    // kept tokens that went on working for a browser the person had signed out.
    [TestMethod]
    public async Task SigningOutInTheBrowser_EndsWhatItsApplicationsHold()
    {
        // Given
        var ada = await PersonAsync("ada@lembos.test");
        var portal = await ApplicationAsync("portal", "Lembos Portal");
        var chrome = await SignInAsync(ada, Chrome);
        var authorization = await AuthorizationAsync(ada, portal, chrome);
        await TokenAsync(ada, portal, minutesAgo: 1, authorization: authorization);

        // When — signed out from that browser
        await InRequest(async services =>
        {
            await SignIns(services).SignOutAsync();
            return true;
        });

        // Then
        Assert.IsFalse(await InRequest(services => Browsers(services).AcceptAsync(chrome)));
        Assert.AreEqual(0, await ValidTokensAsync(ada, authorization), "The Portal stayed signed in after the sign-out.");
    }

    // Why: a session id is guessable by nobody but is still somebody's. Ending another person's session from one's own
    // account page would sign them out of everything.
    [TestMethod]
    public async Task APersonCannotSignOutSomebodyElsesBrowser()
    {
        var ada = await PersonAsync("ada@lembos.test");
        var bob = await PersonAsync("bob@lembos.test");
        var bobs = await SignInAsync(bob, Firefox);

        var ended = await InRequest(async services => await Sessions(services).SignOutBrowserAsync(await Reload(services, ada), bobs));

        Assert.IsFalse(ended);
        Assert.IsTrue(await InRequest(services => Browsers(services).AcceptAsync(bobs)));
    }

    // Why: "everywhere else" has to end every other browser and what its applications hold, and keep the browser
    // that asked with its applications — revoking those too sent the Portal open beside the account page into a dead
    // session. And it must not take with it what is not a session: a permanent authorization is also a person's
    // consent for an agent.
    [TestMethod]
    public async Task SigningOutEverywhereElse_EndsTheOtherBrowsers_KeepsThisOne_AndKeepsConsents()
    {
        // Given — Chrome (this browser) and Firefox both in the Portal, an agent's token, and a consent
        var ada = await PersonAsync("ada@lembos.test");
        var portal = await ApplicationAsync("portal", "Lembos Portal");
        var agent = await ApplicationAsync("agent", "An agent");
        var chrome = await SignInAsync(ada, Chrome);
        var firefox = await SignInAsync(ada, Firefox);
        var chromePortal = await AuthorizationAsync(ada, portal, chrome);
        var firefoxPortal = await AuthorizationAsync(ada, portal, firefox);
        await TokenAsync(ada, portal, minutesAgo: 5, authorization: chromePortal);
        await TokenAsync(ada, portal, minutesAgo: 5, authorization: firefoxPortal);
        await TokenAsync(ada, agent, minutesAgo: 5);
        await ConsentAsync(ada, agent);
        var stamp = await InRequest(async services => await Users(services).GetSecurityStampAsync(await Reload(services, ada)));

        // When
        await InRequest(async services =>
        {
            await Sessions(services).SignOutEverywhereElseAsync(await Reload(services, ada), chrome);
            return true;
        });

        // Then — only this browser, still in the Portal, and no unrecorded one left
        var listed = await InRequest(async services => await Sessions(services).ListAsync(await Reload(services, ada), chrome));
        Assert.AreSequenceEqual([chrome], listed.Select(browser => browser.SessionId).ToList());
        Assert.IsFalse(await InRequest(services => Browsers(services).AcceptAsync(firefox)));
        Assert.AreEqual(1, await ValidTokensAsync(ada, chromePortal), "This browser's Portal session was ended.");
        Assert.AreEqual(0, await ValidTokensAsync(ada, firefoxPortal));
        Assert.AreSequenceEqual(["portal"], listed[0].Applications.Select(application => application.ClientId).ToList());

        Assert.AreNotEqual(stamp,
            await InRequest(async services => await Users(services).GetSecurityStampAsync(await Reload(services, ada))),
            "The stamp did not move, so browsers remembered for the second factor stay remembered.");
        Assert.AreEqual(1, await ValidConsentsAsync(ada), "Signing out withdrew a consent.");
    }

    // ── The store ──

    /// <summary>One request from <see cref="_browser"/>, signed in as whatever its cookie says.</summary>
    private async Task<T> InRequest<T>(Func<IServiceProvider, Task<T>> work, string? userAgent = null)
    {
        await using var scope = _services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var context = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = _browser.Session(IdentityConstants.ApplicationScheme) ?? new ClaimsPrincipal()
        };
        if (userAgent is not null)
            context.Request.Headers.UserAgent = userAgent;
        accessor.HttpContext = context;

        try
        {
            return await work(scope.ServiceProvider);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    /// <summary>Signs <paramref name="person"/> in from a fresh browser, and returns its session.</summary>
    private async Task<string> SignInAsync(ApplicationUser person, string userAgent)
    {
        _browser = new TestBrowser();
        await InRequest(async services =>
        {
            await SignIns(services).SignInAsync(await Reload(services, person), isPersistent: false);
            return true;
        }, userAgent);

        return ServiceAccountSignInManager.SessionId(_browser.Session(IdentityConstants.ApplicationScheme))
               ?? throw new AssertFailedException("The sign-in started no browser session.");
    }

    private Task<ApplicationUser> PersonAsync(string email) =>
        InRequest(async services =>
        {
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

            Assert.IsTrue((await Users(services).CreateAsync(person, "Correct-Horse-9")).Succeeded);
            return person;
        });

    private Task<string> ApplicationAsync(string clientId, string name) =>
        InRequest(async services =>
        {
            var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
            var application = await applications.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = clientId,
                DisplayName = name,
                ClientType = OpenIddictConstants.ClientTypes.Public
            });

            return (await applications.GetIdAsync(application))!;
        });

    /// <summary>The ad-hoc authorization the authorization endpoint issues an application's tokens under, from a browser.</summary>
    private Task<string> AuthorizationAsync(ApplicationUser person, string applicationId, string browserSession) =>
        InRequest(async services =>
        {
            var authorizations = services.GetRequiredService<IOpenIddictAuthorizationManager>();
            var authorization = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = applicationId,
                Subject = person.Id.ToString(),
                Status = OpenIddictConstants.Statuses.Valid,
                Type = OpenIddictConstants.AuthorizationTypes.AdHoc,
                Properties = { [SignedInSessions.BrowserSessionProperty] = JsonSerializer.SerializeToElement(browserSession) }
            });

            return (await authorizations.GetIdAsync(authorization))!;
        });

    private Task TokenAsync(
        ApplicationUser person,
        string applicationId,
        int minutesAgo,
        string type = OpenIddictConstants.TokenTypeHints.RefreshToken,
        string status = OpenIddictConstants.Statuses.Valid,
        string? authorization = null) =>
        InRequest(async services =>
            await services.GetRequiredService<IOpenIddictTokenManager>().CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = applicationId,
                AuthorizationId = authorization,
                Subject = person.Id.ToString(),
                Type = type,
                Status = status,
                CreationDate = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
                ExpirationDate = DateTimeOffset.UtcNow.AddDays(14)
            }));

    private Task ConsentAsync(ApplicationUser person, string applicationId) =>
        InRequest(async services => await services.GetRequiredService<IOpenIddictAuthorizationManager>().CreateAsync(
            new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = applicationId,
                Subject = person.Id.ToString(),
                Status = OpenIddictConstants.Statuses.Valid,
                Type = OpenIddictConstants.AuthorizationTypes.Permanent,
                Scopes = { "platform" }
            }));

    private Task<int> ValidTokensAsync(ApplicationUser person, string authorizationId) =>
        InRequest(async services =>
        {
            var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
            var valid = 0;
            await foreach (var token in tokens.FindBySubjectAsync(person.Id.ToString()))
            {
                if (await tokens.GetAuthorizationIdAsync(token) == authorizationId
                    && await tokens.HasStatusAsync(token, OpenIddictConstants.Statuses.Valid))
                {
                    valid++;
                }
            }

            return valid;
        });

    private Task<int> ValidConsentsAsync(ApplicationUser person) =>
        InRequest(async services =>
        {
            var authorizations = services.GetRequiredService<IOpenIddictAuthorizationManager>();
            var valid = 0;
            await foreach (var authorization in authorizations.FindBySubjectAsync(person.Id.ToString()))
            {
                if (await authorizations.HasStatusAsync(authorization, OpenIddictConstants.Statuses.Valid)
                    && await authorizations.HasTypeAsync(authorization, OpenIddictConstants.AuthorizationTypes.Permanent))
                {
                    valid++;
                }
            }

            return valid;
        });

    private static UserManager<ApplicationUser> Users(IServiceProvider services) =>
        services.GetRequiredService<UserManager<ApplicationUser>>();

    private static SignInManager<ApplicationUser> SignIns(IServiceProvider services) =>
        services.GetRequiredService<SignInManager<ApplicationUser>>();

    private static SignedInSessions Sessions(IServiceProvider services) =>
        services.GetRequiredService<SignedInSessions>();

    private static BrowserSessions Browsers(IServiceProvider services) =>
        services.GetRequiredService<BrowserSessions>();

    private static async Task<ApplicationUser> Reload(IServiceProvider services, ApplicationUser person) =>
        await Users(services).FindByIdAsync(person.Id.ToString()) ?? throw new AssertFailedException("The account is gone.");
}
