namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Reads a catalogued specification document, from the server rather than from the reader's browser.
/// </summary>
/// <remarks>
/// <b>Why the server does this.</b> The browser cannot. The Portal's Content-Security-Policy allows
/// <c>connect-src 'self' blob:</c> and names no external host, so the browser refuses a cross-origin fetch before it
/// is sent. Naming hosts there would fix only half of the problem. A browser cannot read from a host that sends no
/// <c>Access-Control-Allow-Origin</c> header, whatever the policy says, and most internal hosts send none.
/// <para>
/// An interface because <see cref="SpecDocumentFetcher"/> reaches the network, and a page that renders a
/// specification should be testable without one.
/// </para>
/// </remarks>
public interface ISpecDocumentFetcher
{
    /// <summary>
    /// Reads the document at <paramref name="url"/>, or explains why it could not be.
    /// </summary>
    /// <param name="maxBytes">
    /// The most this will hold in memory. A host that declares no length, or declares a false one, would
    /// otherwise decide how much the server allocates.
    /// </param>
    Task<FetchTextResult> FetchAsync(string url, int maxBytes, CancellationToken cancellation);
}
