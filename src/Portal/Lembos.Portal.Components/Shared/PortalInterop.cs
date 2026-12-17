using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Lembos.Portal.Components.Shared;

/// <summary>Whether the specification loaded, and the message to show when it did not.</summary>
public sealed record OpenApiRenderResult(bool Ok, string? Message);

/// <summary>What came back from fetching a document in the browser.</summary>
/// <param name="Ok">Whether <paramref name="Text"/> is the whole document.</param>
/// <param name="Text">The document, when it was read.</param>
/// <param name="Message">Why it was not, written for a reader rather than for a log.</param>
public sealed record FetchTextResult(bool Ok, string? Text, string? Message);

/// <summary>
/// The Portal's JavaScript module, loaded once per circuit and shared by the components that need it.
/// </summary>
/// <remarks>
/// Scoped rather than imported per component. Otherwise two API tabs open in one circuit would each fetch and
/// instantiate the module, and each would hold its own <see cref="IJSObjectReference"/> to dispose. The import itself
/// is still lazy: nothing is fetched until the first component calls something.
/// </remarks>
public sealed class PortalInterop(IJSRuntime js) : IAsyncDisposable
{
    private const string ModulePath = "./_content/Lembos.Portal.Components/js/portal.js";

    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js
        .InvokeAsync<IJSObjectReference>("import", ModulePath)
        .AsTask();

    /// <summary>
    /// Renders an OpenAPI document into the container with the given id, and waits to find out whether it
    /// actually arrived.
    /// </summary>
    /// <remarks>
    /// The renderer fetches the document from the reader's browser. So the two most common failures happen entirely
    /// outside the server's view: an address that does not resolve, and a host that serves no cross-origin headers.
    /// Both look the same as a specification with nothing in it. That is why this returns a result rather than void.
    /// </remarks>
    public async Task<OpenApiRenderResult> RenderOpenApiAsync(
        string containerId, string? url, string? spec, string? contentType, bool isDark)
    {
        var module = await Module;

        return await module.InvokeAsync<OpenApiRenderResult>("renderOpenApi", containerId,
            new { url, spec, contentType, isDark });
    }

    /// <summary>
    /// Disposes an explorer. Swallows the disconnect exceptions, because this most often runs while the circuit is
    /// already closing, and there is nothing left to clean up or to report to.
    /// </summary>
    public async Task DisposeOpenApiAsync(string containerId)
    {
        if (_module is null)
            return;

        try
        {
            var module = await _module;
            await module.InvokeVoidAsync("disposeOpenApi", containerId);
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Draws a documentation page's Mermaid blocks and shows its other code in the read-only editor, in the theme the
    /// reader has, and marks the words a search looked for; then, for a page just opened, scrolls to the heading the
    /// address names. False where a block could not be, and stays as plain code.
    /// </summary>
    public async Task<bool> ShowDocumentationPageAsync(
        ElementReference page, bool dark, IReadOnlyList<string> marked, bool toHeading)
    {
        var module = await Module;
        return await module.InvokeAsync<bool>("showDocumentationPage", page, dark, marked, toHeading);
    }

    /// <summary>
    /// Draws the edges of a <c>FlowCanvas</c> between its boxes, and keeps them drawn as the boxes move.
    /// </summary>
    /// <remarks>
    /// Call it once per canvas. The script watches the container from then on. So when a box grows or a new set of
    /// edges arrives, the edges are drawn again without the component asking.
    /// </remarks>
    public async Task WatchFlowAsync(ElementReference container)
    {
        var module = await Module;
        await module.InvokeVoidAsync("watchFlow", container);
    }

    /// <summary>
    /// Keeps a running log scrolled to its last line as lines arrive, until the reader scrolls up. When the reader
    /// scrolls back to the end, the log follows again. Call it once per element: the script holds the element from
    /// then on.
    /// </summary>
    public async Task FollowLogAsync(ElementReference body)
    {
        var module = await Module;
        await module.InvokeVoidAsync("followLog", body);
    }

    /// <summary>
    /// Marks the box that holds <paramref name="text"/> while its single line is cut short, and keeps it marked as the
    /// box resizes. Each call measures the text again, for text that changed in the same element.
    /// </summary>
    public async Task WatchClipAsync(ElementReference text)
    {
        var module = await Module;
        await module.InvokeVoidAsync("watchClip", text);
    }

    /// <summary>Stops watching a line. Does not fail when the circuit is already gone.</summary>
    public async Task UnwatchClipAsync(ElementReference text)
    {
        if (_module is null)
            return;

        try
        {
            var module = await _module;
            await module.InvokeVoidAsync("unwatchClip", text);
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Moves focus to the page's title, unless something else already holds it. A page left before the call lands, or
    /// a circuit already gone, makes it a no-op.
    /// </summary>
    public async Task FocusTitleAsync()
    {
        try
        {
            var module = await Module;
            await module.InvokeVoidAsync("focusTitle");
        }
        catch (JSDisconnectedException) { }
        catch (TaskCanceledException) { }
    }

    /// <summary>
    /// Lets a handle beside a documentation tab's page resize a column: <c>pages</c> on its left, or <c>outline</c>, its
    /// headings, on its right.
    /// </summary>
    public async Task WatchSplitterAsync(ElementReference handle, ElementReference body, string column)
    {
        var module = await Module;
        await module.InvokeVoidAsync("watchSplitter", handle, body, column);
    }

    /// <summary>Where the current word a search marked is on a page, and how many there are.</summary>
    public sealed record FoundWords(int Index, int Count);

    /// <summary>Makes the marked word at <paramref name="index"/>, counted round, the current one, and scrolls to it.</summary>
    public async Task<FoundWords> GoToFoundAsync(ElementReference page, int index)
    {
        var module = await Module;
        return await module.InvokeAsync<FoundWords>("goToFound", page, index);
    }

    /// <summary>Where the current word a search marked is on a page, and how many there are.</summary>
    public async Task<FoundWords> FoundOnAsync(ElementReference page)
    {
        var module = await Module;
        return await module.InvokeAsync<FoundWords>("foundOn", page);
    }

    /// <summary>Marks in a documentation page's outline the heading being read, as the reader scrolls.</summary>
    public async Task WatchOutlineAsync(ElementReference reading)
    {
        var module = await Module;
        await module.InvokeVoidAsync("watchOutline", reading);
    }

    /// <summary>Scrolls only as far as needed to show the element <paramref name="selector"/> finds.</summary>
    public async Task KeepInViewAsync(string selector)
    {
        var module = await Module;
        await module.InvokeVoidAsync("keepInView", selector);
    }

    /// <summary>Brings the element <paramref name="selector"/> finds to the top of whichever box scrolls it.</summary>
    public async Task BringIntoViewAsync(string selector)
    {
        var module = await Module;
        await module.InvokeVoidAsync("bringIntoView", selector);
    }

    /// <summary>Stops watching a canvas. Does not fail when the circuit is already gone.</summary>
    public async Task UnwatchFlowAsync(ElementReference container)
    {
        if (_module is null)
            return;

        try
        {
            var module = await _module;
            await module.InvokeVoidAsync("unwatchFlow", container);
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Renders a document in the code editor, reporting whether it could be loaded at all.
    /// </summary>
    /// <remarks>
    /// A <c>false</c> is not an error worth showing. The caller has already rendered the document as plain text, so a
    /// failed upgrade still leaves the reader something to read. That is why this returns false rather than throws.
    /// <para>
    /// The schema is passed per editor rather than set once for the page. Two editors on one screen, as in the
    /// blueprint dialog, describe different documents. A single global default would check one of them against the
    /// other's rules.
    /// </para>
    /// <para>
    /// The heights bound the editor itself, not the element it is given. The minimum makes an empty editor still look
    /// like a place for a document. The maximum is the height the editor scrolls inside rather than grows past. When
    /// both are null, the editor is exactly as tall as its document, however tall that is.
    /// </para>
    /// </remarks>
    /// <param name="graphqlSchemaUrl">
    /// A GraphQL schema to complete and check a query against as it is typed. The editor fetches it itself, and the
    /// browser keeps it, so it is not sent down the circuit.
    /// </param>
    /// <param name="runs">Whether Ctrl/Cmd+Enter calls the owner's <c>OnEditorRun</c>.</param>
    /// <param name="label">What a screen reader calls the editor.</param>
    public async Task<bool> CreateEditorAsync(
        string containerId,
        string? value,
        string? contentType,
        bool readOnly,
        bool dark,
        string? minHeight = null,
        string? maxHeight = null,
        object? schema = null,
        DotNetObjectReference<object>? owner = null,
        string? graphqlSchemaUrl = null,
        bool runs = false,
        string? label = null)
    {
        var module = await Module;
        return await module.InvokeAsync<bool>("createEditor", containerId, new
        {
            label,
            value,
            contentType,
            readOnly,
            dark,
            minHeight,
            maxHeight,
            schema,
            graphqlSchemaUrl,
            runs,
            dotNet = owner
        });
    }

    /// <summary>
    /// Shows <paramref name="before"/> against <paramref name="after"/>, read-only, with the changes between them
    /// marked. Returns false when it cannot, and the caller's plain rendering stays. It is disposed and themed by its
    /// container's id, as an editor is.
    /// </summary>
    /// <param name="compact">
    /// Only what changed, with a few lines around it. Otherwise everything, with the changes marked.
    /// </param>
    /// <param name="split">Side by side. Otherwise one column, with what was removed above what replaced it.</param>
    public async Task<bool> CreateDiffAsync(
        string containerId, string before, string after, string? contentType, bool dark, string? maxHeight = null,
        bool compact = true, bool split = false)
    {
        var module = await Module;
        return await module.InvokeAsync<bool>(
            "createDiff", containerId, new { before, after, contentType, dark, maxHeight, compact, split });
    }

    /// <summary>The editor's text, read on demand rather than bound on every keystroke.</summary>
    public async Task<string?> EditorValueAsync(string containerId)
    {
        var module = await Module;
        return await module.InvokeAsync<string?>("editorValue", containerId);
    }

    /// <summary>
    /// The schema violations the editor is currently showing, so a form can refuse before the server does.
    /// </summary>
    /// <remarks>
    /// Refusing here is a convenience, never the enforcement. The Orchestrator validates the document anyway. A form
    /// that trusted this would trust the browser to decide what is well-formed.
    /// </remarks>
    public async Task<IReadOnlyList<string>> EditorProblemsAsync(string containerId)
    {
        var module = await Module;
        return await module.InvokeAsync<string[]>("editorProblems", containerId);
    }

    /// <summary>
    /// Follows the page's theme, without rebuilding the editor.
    /// </summary>
    /// <remarks>
    /// Changed in place rather than recreated. Rebuilding would discard the cursor, the selection, the scroll position
    /// and the undo history. So switching the theme during an edit would lose the author's place, and their way to undo
    /// what they had just typed.
    /// <para>
    /// Does nothing when the editor was never created. A page that shows its plain-text fallback has no theme to
    /// change, and that is not a failure worth reporting.
    /// </para>
    /// </remarks>
    public async Task SetEditorThemeAsync(string containerId, bool dark)
    {
        if (_module is null)
            return;

        try
        {
            var module = await Module;
            await module.InvokeVoidAsync("setEditorTheme", containerId, dark);
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
    }

    public async Task SetEditorValueAsync(string containerId, string? value)
    {
        var module = await Module;
        await module.InvokeVoidAsync("setEditorValue", containerId, value);
    }

    /// <summary>Disposes an editor. Safe to call for a container that never had one.</summary>
    public async Task DisposeEditorAsync(string containerId)
    {
        if (_module is null)
            return;

        try
        {
            var module = await Module;
            await module.InvokeVoidAsync("disposeEditor", containerId);
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Reads a text document from a URL, in the browser.
    /// </summary>
    /// <remarks>
    /// It runs in the browser rather than on the server on purpose. The URL is carried on a published spec version and
    /// set by whoever published it. Fetching it on the server would let a catalog entry point the Portal's process at
    /// any address the process can reach. Here the request is the reader's own, and CORS limits it. That is also why a
    /// host that serves no CORS headers reports a failure rather than a document.
    /// </remarks>
    /// <param name="maxBytes">
    /// The largest document that will be inlined. Whatever is read crosses the circuit twice, so this is a
    /// cap on the connection rather than on the renderer.
    /// </param>
    public async Task<FetchTextResult> FetchTextAsync(string url, int maxBytes)
    {
        var module = await Module;
        return await module.InvokeAsync<FetchTextResult>("fetchText", url, maxBytes);
    }

    /// <summary>What a page keeps in this browser under <paramref name="key"/>, or null.</summary>
    /// <remarks>
    /// The browser's own storage, so it stays on this machine and survives a sign-out. Keep nothing there that the
    /// platform would not show to whoever uses the browser next: what a person wrote, never what the API answered.
    /// </remarks>
    public async Task<string?> ReadStoredAsync(string key)
    {
        var module = await Module;
        return await module.InvokeAsync<string?>("readStored", key);
    }

    /// <summary>Keeps <paramref name="value"/> in this browser, reporting whether the browser accepted it.</summary>
    public async Task<bool> WriteStoredAsync(string key, string value)
    {
        var module = await Module;
        return await module.InvokeAsync<bool>("writeStored", key, value);
    }

    /// <summary>Copies text, reporting whether the browser actually accepted it.</summary>
    public async Task<bool> CopyTextAsync(string text)
    {
        var module = await Module;
        return await module.InvokeAsync<bool>("copyText", text);
    }

    /// <summary>Saves <paramref name="text"/> as a file named <paramref name="fileName"/>.</summary>
    public async Task DownloadTextAsync(string fileName, string text, string contentType)
    {
        var module = await Module;
        await module.InvokeVoidAsync("downloadText", fileName, text, contentType);
    }

    /// <summary>
    /// Saves <paramref name="content"/>, such as a zip or an image, as a file named <paramref name="fileName"/>.
    /// </summary>
    /// <remarks>
    /// Sent as a separate stream, in chunks, rather than inside the call's single message. Blazor's own file downloads
    /// work the same way. So a file is not limited to the size of a circuit message.
    /// </remarks>
    public async Task DownloadFileAsync(string fileName, byte[] content, string contentType)
    {
        var module = await Module;
        using var stream = new DotNetStreamReference(new MemoryStream(content));
        await module.InvokeVoidAsync("downloadFile", fileName, stream, contentType);
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is null)
            return;

        try
        {
            var module = await _module;
            await module.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Calls <c>OpenFromShortcut</c> on the target when Ctrl K, or Cmd K, is pressed. Returns its id to stop.</summary>
    public async Task<int> WatchSearchShortcutAsync<T>(DotNetObjectReference<T> target) where T : class
    {
        var module = await Module;
        return await module.InvokeAsync<int>("watchSearchShortcut", target);
    }

    /// <summary>Stops a shortcut. Swallows the disconnect exceptions, as the circuit is often closing.</summary>
    public async Task UnwatchSearchShortcutAsync(int id)
    {
        if (_module is null)
            return;

        try
        {
            var module = await _module;
            await module.InvokeVoidAsync("unwatchSearchShortcut", id);
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
    }
}
