using System.Text.Json;
using HotChocolate.Language;
using Lembos.Components;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;

namespace Lembos.Portal.Components.Reference;

public partial class ApiQueryConsole : ComponentBase
{
    [Inject] private ApiConsoleRunner Runner { get; set; } = null!;

    [Inject] private PortalInterop Interop { get; set; } = null!;

    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;

    [Inject] private IDialogService Dialogs { get; set; } = null!;

    [Inject] private PlatformApiAddress Address { get; set; } = null!;

    /// <summary>The root query field to open a tab for, from the reference's "Try it".</summary>
    [Parameter] public ApiField? Field { get; set; }

    /// <summary>One of the Portal's own queries to open a tab for. It comes before a field.</summary>
    [Parameter] public ApiExample? Example { get; set; }

    /// <summary>Called when the person picks an example, so the page can put it in the address.</summary>
    [Parameter] public EventCallback<ApiExample?> ExampleChanged { get; set; }

    [Parameter, EditorRequired] public ApiSchema Schema { get; set; } = null!;

    [Parameter, EditorRequired] public ApiConsoleState State { get; set; } = null!;

    protected PlaygroundTab? Active => State.Active;

    protected bool Running { get; private set; }

    private bool _variablesOpen = true;
    private bool _copied;
    private bool _copiedCurl;
    private DocumentEditor? _query;
    private DocumentEditor? _variables;
    private string? _storageKey;

    private static readonly JsonSerializerOptions Stored = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    protected override void OnParametersSet()
    {
        if (State.Loaded)
            OpenStart();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || State.Loaded)
            return;

        // Read once the circuit can reach the browser: the tabs are kept there, under the person's own key, so two
        // people sharing a browser profile do not open each other's queries.
        var user = (await Authentication.GetAuthenticationStateAsync()).User;
        var subject = user.FindFirst("sub")?.Value ?? user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        _storageKey = PersonStorage.Key("playground", subject);

        if (await Interop.ReadStoredAsync(_storageKey) is { Length: > 0 } stored)
        {
            try
            {
                var kept = JsonSerializer.Deserialize<ApiConsoleState>(stored, Stored);
                State.Tabs = kept?.Tabs ?? [];
                State.ActiveId = kept?.ActiveId;
            }
            catch (JsonException)
            {
                // Written by an older Portal, or by hand. Starting again empty is better than a page that cannot open.
            }
        }

        State.Loaded = true;
        OpenStart();
        if (State.Tabs.Count == 0)
            State.Open(ApiSampleQuery.Blank.Document, ApiSampleQuery.Blank.Variables, startedFrom: null);

        await SaveAsync();
        StateHasChanged();
    }

    /// <summary>Opens the tab the address asks for, once: a field's sample, or one of the Portal's queries.</summary>
    private void OpenStart()
    {
        var start = Example is not null ? $"example:{Example.Name}" : Field is not null ? $"field:{Field.Name}" : null;
        if (start is null || start == State.HandledStart)
            return;

        State.HandledStart = start;
        var (document, variables) = Example is { } example
            ? (example.Document, example.Variables)
            : ApiSampleQuery.For(Field!, Schema) is var sample ? (sample.Document, sample.Variables) : default;
        State.Open(document, variables, start);
        _ = SaveAsync();
    }

    protected void Activate(PlaygroundTab tab)
    {
        State.ActiveId = tab.Id;
        _ = SaveAsync();
    }

    /// <summary>Asks what the new tab starts from: an empty operation, or one of the Portal's queries.</summary>
    /// <remarks>
    /// Not a routed dialog: it changes nothing and needs no permission, so there is no address worth sharing that
    /// opens it. A chosen example goes through the page, so the address names it as "Try it" does.
    /// </remarks>
    protected async Task NewTabAsync()
    {
        var dialog = await Dialogs.ShowAsync<NewOperation>("New operation");
        if (await dialog.Result is not { Canceled: false, Data: NewOperationChoice choice })
            return;

        if (choice.Example is { } example)
        {
            await ExampleChanged.InvokeAsync(example);
            return;
        }

        State.Open(ApiSampleQuery.Blank.Document, ApiSampleQuery.Blank.Variables, startedFrom: null);
        await SaveAsync();
    }

    protected async Task CloseAsync(PlaygroundTab tab)
    {
        State.Close(tab.Id);
        if (State.Tabs.Count == 0)
            State.Open(ApiSampleQuery.Blank.Document, ApiSampleQuery.Blank.Variables, startedFrom: null);
        await SaveAsync();
    }

    protected async Task DocumentChanged(string? value)
    {
        if (Active is { } tab)
        {
            tab.Document = value ?? "";
            await SaveAsync();
        }
    }

    protected async Task VariablesChanged(string? value)
    {
        if (Active is { } tab)
        {
            tab.Variables = value ?? "";
            await SaveAsync();
        }
    }

    /// <summary>Lays the query out again, as GraphQL is printed. Comments are dropped, because the printer has none.</summary>
    protected async Task PrettifyAsync()
    {
        if (Active is not { } tab)
            return;

        tab.Document = (_query is null ? null : await _query.CurrentValueAsync()) ?? tab.Document;
        try
        {
            tab.Document = Utf8GraphQLParser.Parse(tab.Document).ToString(indented: true) + "\n";
            await SaveAsync();
        }
        catch (SyntaxException exception)
        {
            tab.Result = ApiConsoleResult.Refused(
                $"The query does not parse, at line {exception.Line}, column {exception.Column}: {exception.Message}");
        }
    }

    protected async Task RunAsync()
    {
        if (Running || Active is not { } tab)
            return;

        Running = true;
        _copied = false;
        _copiedCurl = false;
        tab.Result = null;
        try
        {
            // Read from the editors, not the bound values, which follow what is typed on a debounce: a query run
            // straight after an edit would otherwise run without it.
            tab.Document = (_query is null ? null : await _query.CurrentValueAsync()) ?? tab.Document;
            if (_variablesOpen && _variables is not null)
                tab.Variables = await _variables.CurrentValueAsync() ?? tab.Variables;
            await SaveAsync();
            tab.Result = await Runner.RunAsync(tab.Document, tab.Variables, CancellationToken.None);
        }
        catch (HttpRequestException exception)
        {
            tab.Result = ApiConsoleResult.Refused($"The API could not be reached: {exception.Message}");
        }
        finally
        {
            Running = false;
        }
    }

    /// <summary>Copies what is in the editors now as a command to run from a terminal, with the person's own token.</summary>
    private async Task CopyCurlAsync()
    {
        if (Active is not { } tab)
            return;

        var document = (_query is null ? null : await _query.CurrentValueAsync()) ?? tab.Document;
        var variables = _variablesOpen && _variables is not null ? await _variables.CurrentValueAsync() ?? tab.Variables : tab.Variables;
        _copiedCurl = await Interop.CopyTextAsync(ApiCurl.For(Address.GraphQLUrl, document, variables));
    }

    private async Task CopyAsync() =>
        _copied = Active?.Result is { Sent: true } result && await Interop.CopyTextAsync(result.Body);

    private async Task SaveAsync()
    {
        if (_storageKey is null)
            return;

        // A browser that refuses storage still has a working playground; it just forgets on reload.
        await Interop.WriteStoredAsync(_storageKey, JsonSerializer.Serialize(State, Stored));
    }
}
