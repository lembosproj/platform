using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Lembos.Portal.Components.Reference;

/// <summary>One query open in the playground, as a tab.</summary>
public sealed partial class PlaygroundTab
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Document { get; set; } = "";

    public string Variables { get; set; } = "{}";

    /// <summary>What it was started from (a field's sample or one of the Portal's queries), so it is opened again
    /// rather than added twice.</summary>
    public string? StartedFrom { get; set; }

    /// <summary>The last answer. Never kept in the browser: it is the platform's data, and the browser's storage is
    /// readable by whoever uses it next.</summary>
    [JsonIgnore]
    public ApiConsoleResult? Result { get; set; }

    /// <summary>The operation's name, as the tab and the Run button call it, or null for an unnamed one.</summary>
    [JsonIgnore]
    public string? OperationName => OperationNameIn().Match(Document) is { Success: true } match ? match.Groups[1].Value : null;

    [GeneratedRegex(@"^\s*(?:query|mutation|subscription)\s+([_A-Za-z][_0-9A-Za-z]*)", RegexOptions.Multiline)]
    private static partial Regex OperationNameIn();
}

/// <summary>
/// The playground's tabs, kept by the page so they outlive the tab that shows them, and in the browser so they outlive
/// the page: a person's half-written queries are still there tomorrow.
/// </summary>
public sealed class ApiConsoleState
{
    /// <summary>How many tabs are kept. Past it the oldest closes, so the browser's storage stays small.</summary>
    public const int MaxTabs = 20;

    public List<PlaygroundTab> Tabs { get; set; } = [];

    public string? ActiveId { get; set; }

    [JsonIgnore]
    public bool Loaded { get; set; }

    /// <summary>The last start the address asked for, so it is acted on once, not on every render.</summary>
    [JsonIgnore]
    public string? HandledStart { get; set; }

    [JsonIgnore]
    public PlaygroundTab? Active => Tabs.FirstOrDefault(tab => tab.Id == ActiveId) ?? Tabs.FirstOrDefault();

    public PlaygroundTab Open(string document, string variables, string? startedFrom)
    {
        if (startedFrom is not null && Tabs.FirstOrDefault(tab => tab.StartedFrom == startedFrom) is { } open)
        {
            ActiveId = open.Id;
            return open;
        }

        var tab = new PlaygroundTab { Document = document, Variables = variables, StartedFrom = startedFrom };
        Tabs.Add(tab);
        while (Tabs.Count > MaxTabs)
            Tabs.RemoveAt(0);
        ActiveId = tab.Id;
        return tab;
    }

    public void Close(string id)
    {
        var index = Tabs.FindIndex(tab => tab.Id == id);
        if (index < 0)
            return;

        Tabs.RemoveAt(index);
        if (ActiveId == id)
            ActiveId = Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)].Id;
    }
}
