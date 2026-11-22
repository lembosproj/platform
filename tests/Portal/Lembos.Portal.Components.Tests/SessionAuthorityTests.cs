using System.Security.Claims;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Authorization;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// How a person's circuit comes to carry the permissions Identity issues them now, rather than those they signed in
/// with.
/// </summary>
[TestClass]
public class SessionAuthorityTests
{
    private const string SessionId = "session-1";
    private static readonly Guid Person = Guid.CreateVersion7();
    private static readonly Guid Reviewer = Guid.CreateVersion7();

    private const string Read = "catalog:components:read";
    private const string Write = "catalog:components:write";

    // ── The circuit's principal ──

    // Why: until a token is applied, the framework's principal is the one a prerender and the first render see; one
    // stripped of its permissions there would hide every action until the session authority caught up.
    [TestMethod]
    public async Task NothingApplied_LeavesTheSignInsPermissions()
    {
        // Given
        var provider = SignedIn(Read);

        // When
        var user = (await provider.GetAuthenticationStateAsync()).User;

        // Then
        Assert.IsTrue(user.HasPermission(Read));
    }

    [TestMethod]
    public async Task Applied_ReplacesThePermissionsTheSignInCarried()
    {
        // Given
        var provider = SignedIn(Read);

        // When
        provider.Apply(Set(Write));
        var user = (await provider.GetAuthenticationStateAsync()).User;

        // Then
        Assert.IsFalse(user.HasPermission(Read));
        Assert.IsTrue(user.HasPermission(Write));
        Assert.AreEqual(Person, user.PrincipalId);
    }

    // Why: the framework sets the person again when a circuit reconnects, from the sign-in ticket. Taken as it came,
    // that put back the permissions somebody had at sign-in, and an action taken away would reappear after a blip.
    [TestMethod]
    public async Task AReconnect_KeepsThePermissionsApplied()
    {
        // Given
        var provider = SignedIn(Read);
        provider.Apply(Set(Write));

        // When
        provider.SetAuthenticationState(Task.FromResult(new AuthenticationState(Principal(Read))));
        var user = (await provider.GetAuthenticationStateAsync()).User;

        // Then
        Assert.IsFalse(user.HasPermission(Read));
        Assert.IsTrue(user.HasPermission(Write));
    }

    // Why: every page re-reads when the person's permissions change. Telling them for a renewal that changed nothing
    // would re-read every open page each time a token was renewed.
    [TestMethod]
    public void TheSamePermissionsAgain_TellNobody()
    {
        // Given
        var provider = SignedIn(Read);
        provider.Apply(Set(Write));
        var told = 0;
        provider.AuthenticationStateChanged += _ => told++;

        // When
        provider.Apply(Set(Write));

        // Then
        Assert.AreEqual(0, told);
    }

    // ── The session authority ──

    [TestMethod]
    public async Task Starting_AppliesTheSessionsCurrentToken()
    {
        // Given — a token renewed since sign-in, by another circuit of the same session
        var session = new Session(token: Set(Read, Write), access: new PersonAccess(Set(Read, Write), false, []));

        // When
        await session.StartAsync();

        // Then
        CollectionAssert.AreEquivalent(new[] { Read, Write }, session.Provider.Permissions!.ToList());
    }

    // Why: the point of the whole mechanism. Once Identity holds a change, a token issued now carries it, and the
    // circuit's actions should be the ones the API will accept.
    [TestMethod]
    public async Task AChangeIdentityHolds_RenewsTheTokenOnce_AndAppliesIt()
    {
        // Given
        var session = new Session(token: Set(Read), access: new PersonAccess(Set(Read, Write), false, []));
        session.Tokens.Renewed = Set(Read, Write);

        // When
        await session.StartAsync();
        await Eventually(() => session.Provider.Permissions!.Contains(Write));

        // Then
        Assert.AreEqual(1, session.Tokens.Renewals);
    }

    // Why: before the sync confirms, Identity still holds the old roles, and a token asked for then carries the old
    // permissions — a token spent for nothing, and an answer the circuit would take as final.
    [TestMethod]
    public async Task AChangeIdentityDoesNotHoldYet_RenewsNothing()
    {
        // Given
        var session = new Session(token: Set(Read), access: new PersonAccess(Set(Read, Write), true, []));

        // When
        await session.StartAsync();
        await session.Settled();

        // Then
        Assert.AreEqual(0, session.Tokens.Renewals);
        Assert.IsFalse(session.Provider.Permissions!.Contains(Write));
    }

    // Why: the person's own record is announced for a rename or a new address too, and the token should be renewed
    // only for what changes what they may do.
    [TestMethod]
    public async Task PermissionsUnchanged_RenewNothing()
    {
        // Given
        var session = new Session(token: Set(Read), access: new PersonAccess(Set(Read), false, []));
        await session.StartAsync();
        await session.Settled();

        // When
        session.Hub.Announce(Person);
        await session.Settled();

        // Then
        Assert.AreEqual(0, session.Tokens.Renewals);
    }

    // Why: a role's permissions changed reach its holders through the role, not through them — a session that did not
    // follow the roles it holds would hear nothing until its next routine refresh.
    [TestMethod]
    public async Task TheSyncConfirmingAHeldRole_RenewsTheToken()
    {
        // Given — the role's change committed, not yet confirmed
        var session = new Session(token: Set(Read), access: new PersonAccess(Set(Read, Write), true, [Reviewer]));
        session.Tokens.Renewed = Set(Read, Write);
        await session.StartAsync();
        await session.Settled();

        // When — the sync confirms, which is announced on the role
        session.Access.Answer = new PersonAccess(Set(Read, Write), false, [Reviewer]);
        session.Hub.Announce(Reviewer);
        await Eventually(() => session.Provider.Permissions!.Contains(Write));

        // Then
        Assert.IsTrue(session.Hub.Follows(Person));
        Assert.IsTrue(session.Hub.Follows(Reviewer));
        Assert.AreEqual(1, session.Tokens.Renewals);
    }

    // ── Fixtures ──

    private static IReadOnlySet<string> Set(params string[] permissions) => permissions.ToHashSet(StringComparer.Ordinal);

    private static ClaimsPrincipal Principal(params string[] permissions) =>
        new(new ClaimsIdentity(
            [new Claim("sub", Person.ToString()), .. permissions.Select(value => new Claim(LembosClaims.Permission, value))],
            authenticationType: "test"));

    private static SessionAuthenticationStateProvider SignedIn(params string[] permissions)
    {
        var provider = new SessionAuthenticationStateProvider();
        provider.SetAuthenticationState(Task.FromResult(new AuthenticationState(Principal(permissions))));
        return provider;
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
            await Task.Delay(20);

        Assert.IsTrue(condition(), "Not within two seconds.");
    }

    private sealed class Session
    {
        public Session(IReadOnlySet<string> token, PersonAccess access)
        {
            Tokens = new FakeTokens(token);
            Access = new FakeAccess { Answer = access };
            Provider = SignedIn();
            Authority = new SessionAuthority(Provider, Tokens, Access, Hub, NullLogger<SessionAuthority>.Instance)
            {
                Settle = TimeSpan.FromMilliseconds(10)
            };
        }

        public FakeTokens Tokens { get; }

        public FakeAccess Access { get; }

        public FollowingHub Hub { get; } = new();

        public SessionAuthenticationStateProvider Provider { get; }

        public SessionAuthority Authority { get; }

        public Task StartAsync() => Authority.StartAsync(SessionId, Person);

        /// <summary>Every read the authority has started, finished.</summary>
        public async Task Settled()
        {
            await Task.Delay(60);
            await Access.Idle();
        }
    }

    private sealed class FakeTokens(IReadOnlySet<string> permissions) : ISessionTokens
    {
        private SessionToken _current = new("token-0", permissions);

        public int Renewals { get; private set; }

        public IReadOnlySet<string>? Renewed { get; set; }

        public Task<SessionToken?> CurrentAsync(string sessionId, CancellationToken cancellationToken) =>
            Task.FromResult<SessionToken?>(_current);

        public Task<SessionToken?> RenewAsync(string sessionId, SessionToken replacing, CancellationToken cancellationToken)
        {
            Renewals++;
            _current = new SessionToken($"token-{Renewals}", Renewed ?? replacing.Permissions);
            return Task.FromResult<SessionToken?>(_current);
        }
    }

    private sealed class FakeAccess : IPersonAccessReader
    {
        private int _reading;

        public PersonAccess? Answer { get; set; }

        public async Task<PersonAccess?> ReadAsync(Guid personId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reading);
            try
            {
                await Task.Yield();
                return Answer;
            }
            finally
            {
                Interlocked.Decrement(ref _reading);
            }
        }

        public async Task Idle()
        {
            while (Volatile.Read(ref _reading) > 0)
                await Task.Delay(10);
        }
    }

    private sealed class FollowingHub : IEntityActivityHub
    {
        private readonly List<(ActivityKey Key, IActivityListener Listener)> _following = [];

        public bool Follows(Guid id)
        {
            lock (_following)
                return _following.Any(entry => entry.Key == ActivityKey.Entity(id));
        }

        public IDisposable Follow(ActivityKey key, IActivityListener listener)
        {
            lock (_following)
                _following.Add((key, listener));

            return new Unfollow(() =>
            {
                lock (_following)
                    _following.Remove((key, listener));
            });
        }

        public void Announce(Guid id)
        {
            List<IActivityListener> listeners;

            lock (_following)
                listeners = [.. _following.Where(entry => entry.Key == ActivityKey.Entity(id)).Select(entry => entry.Listener)];

            foreach (var listener in listeners)
                listener.OnActivity(new EntityActivity(id, "user", "changed", 2, DateTimeOffset.UtcNow));
        }

        private sealed class Unfollow(Action leave) : IDisposable
        {
            public void Dispose() => leave();
        }
    }
}
