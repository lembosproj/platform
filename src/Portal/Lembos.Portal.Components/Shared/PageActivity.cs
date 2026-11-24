namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Whether the page on screen is reading, for the bar under the app bar (<c>PageProgress</c>). One per circuit.
/// </summary>
/// <remarks>
/// Held by the page that started the read. A page that the reader has already left can still finish a read, and
/// that end must not stop the bar for the page that replaced it.
/// </remarks>
public sealed class PageActivity
{
    private object? _reader;

    public bool Reading => _reader is not null;

    public event Action? Changed;

    public void Started(object page)
    {
        if (ReferenceEquals(_reader, page))
            return;

        _reader = page;
        Changed?.Invoke();
    }

    public void Ended(object page)
    {
        if (!ReferenceEquals(_reader, page))
            return;

        _reader = null;
        Changed?.Invoke();
    }
}
