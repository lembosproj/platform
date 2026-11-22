using Lembos.Core.Authorization;

namespace Lembos.Platform.Worker.Hosting.Authentication;

/// <summary>
/// Which service account the calls on this async flow authenticate as.
/// </summary>
/// <remarks>
/// An ambient scope rather than a handler per client, because the generated Orchestrator client has one pipeline and
/// can hold only one token handler. Handlers added per worker would chain onto that pipeline, and the order they ran
/// in would decide which account a call carried. A worker interceptor enters the scope, so no activity can forget it,
/// and an activity outside a scope gets no token rather than another account's.
/// </remarks>
internal static class ServiceAccountScope
{
    private static readonly AsyncLocal<BuiltInServiceAccount?> Current = new();

    /// <summary>The account this flow acts as, or null outside any scope.</summary>
    public static BuiltInServiceAccount? Account => Current.Value;

    /// <summary>Acts as <paramref name="account"/> until the returned handle is disposed.</summary>
    public static IDisposable Enter(BuiltInServiceAccount account)
    {
        var previous = Current.Value;
        Current.Value = account;

        return new Restore(previous);
    }

    private sealed class Restore(BuiltInServiceAccount? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
