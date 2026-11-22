namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The signed-in session behind one open page, and the moment it ends.
/// </summary>
/// <remarks>
/// A page runs on a circuit that makes no requests of its own. The Identity Server stops extending the session when
/// the person signs out everywhere else from another browser, or signs out of the Portal from their account page.
/// Without this class, nothing would then send them back to sign in: the page would stay up and every call it made
/// would be refused. The token handler ends this session when a call finds the session over. The layout then reloads
/// the page. The session's ticket is gone, so the page is challenged and goes through Identity.
/// <para>
/// Scoped, so there is one per circuit. When one page's session ends, that says nothing about another page's session.
/// </para>
/// </remarks>
public sealed class PortalSession
{
    private int _ended;

    /// <summary>Raised once, the first time the session is found to be over.</summary>
    public event Action? Ended;

    public bool HasEnded => Volatile.Read(ref _ended) == 1;

    /// <summary>
    /// Marks the session as over. It tells the page only the first time. Every call that follows finds the same.
    /// </summary>
    public void End()
    {
        if (Interlocked.Exchange(ref _ended, 1) == 0)
            Ended?.Invoke();
    }
}
