namespace Lembos.Orchestrator.Application.Abstractions;

/// <summary>
/// Makes the unit of work check one aggregate against the concurrency token that its caller read (see ADR008).
/// </summary>
/// <remarks>
/// Whatever loads the aggregate compares the token where it loads it, against the token as loaded. That one comparison
/// closes both windows. A change saved between the caller's read and the handler's load is not missed. And from the
/// load to the commit, the concurrency token already refuses a change saved in between. A pipeline behavior on its own
/// could only read the token again next to the handler's load, and a save between the two would not be caught.
/// </remarks>
public interface IExpectedConcurrencyToken
{
    /// <summary>
    /// Until the returned handle is disposed, loading <paramref name="id"/> at any token other than
    /// <paramref name="concurrencyToken"/> throws <see cref="Exceptions.StaleConcurrencyTokenException"/>. The call
    /// itself throws it too when the aggregate is already loaded at another token.
    /// </summary>
    IDisposable Expect(Guid id, long concurrencyToken);

    /// <summary>
    /// Whether the expected aggregate was loaded, and so compared, since <see cref="Expect"/> was called.
    /// </summary>
    bool Compared { get; }
}
