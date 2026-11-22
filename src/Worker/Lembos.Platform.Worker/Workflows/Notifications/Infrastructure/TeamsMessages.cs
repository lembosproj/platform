using System.Text.Json.Nodes;

namespace Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;

/// <summary>A message as Teams takes it: an Adaptive Card, and the line a phone's notification shows instead.</summary>
internal sealed record TeamsMessage(string Summary, JsonObject Card)
{
    /// <summary>The activity that carries it: the card alone.</summary>
    /// <remarks>
    /// Never text beside the card. Teams shows the two as separate messages and answers with the id of one, so an edit
    /// would leave the other saying something that is no longer true.
    /// </remarks>
    public JsonObject Activity() => new()
    {
        ["type"] = "message",
        ["summary"] = Summary,
        ["attachments"] = new JsonArray
        {
            new JsonObject { ["contentType"] = "application/vnd.microsoft.card.adaptive", ["content"] = Card.DeepClone() }
        }
    };
}

/// <summary>A notification as Teams shows it, laid out as in Slack, and the same once answered (ADR019).</summary>
/// <remarks>
/// Every line is a text run, never a text block. A text block reads a subset of markdown, so a component named
/// <c>cart_service_v2</c> would come out half in italics, and not every Teams client honours escaping. A run is shown
/// as written.
/// </remarks>
internal static class TeamsMessages
{
    // Teams' container styles rather than the theme's colours Slack's bar takes: a card cannot be given a colour, only a
    // style, which Teams draws in the reader's own theme.
    private const string Primary = "accent";
    private const string Success = "good";
    private const string Warning = "warning";
    private const string Error = "attention";
    private const string Normal = "default";

    /// <summary>What Teams shows where the card cannot be — a phone's notification, the activity feed.</summary>
    public static string Summary(OwedDelivery delivery) =>
        delivery.Settlement is { } answered
            ? $"{delivery.Title} — {answered}"
            : $"{delivery.Label}: {delivery.Title}";

    public static TeamsMessage Notification(OwedDelivery delivery, string link)
    {
        var (mark, style) = Flag(delivery);

        var box = new JsonArray();
        if (delivery.Settlement is { } settlement)
        {
            box.Add(Section(settlement, bold: true));
            box.Add(Context(delivery.Summary, struck: true));
        }
        else
        {
            box.Add(Section(delivery.Summary));
        }

        box.Add(OpenInLembos(link));
        box.Add(Context(delivery.SentBecause));

        return new TeamsMessage(Summary(delivery), Card([Topic(mark, delivery.Label), Header(delivery.Title), Box(style, box)]));
    }

    /// <summary>The code that connects a channel or a person's Teams, and where to enter it.</summary>
    public static TeamsMessage Code(string code, string? groupName)
    {
        var (label, where) = groupName is { } group
            ? ("Connect this channel", $"where this channel was added to {group}'s notifications")
            : ("Connect your Teams", "in your Lembos notification settings, to have your notifications sent to you here");

        return new TeamsMessage(
            $"Your Lembos connection code is {code}.",
            Card(
            [
                Topic("🔑", label),
                Header(code),
                Box(Primary,
                [
                    Section($"Enter this code {where}."),
                    Context("It works for a day. Nothing is sent here until it is entered — if you do not know why you "
                            + "got it, you can ignore it.")
                ])
            ]));
    }

    /// <summary>
    /// A posted code once it connected its destination (success style), or once a newer code replaced it (untinted).
    /// </summary>
    public static TeamsMessage CodeSettled(bool forGroup, bool connected)
    {
        var label = forGroup ? "Connect this channel" : "Connect your Teams";

        if (!connected)
        {
            return new TeamsMessage(
                "This Lembos connection code was replaced by a newer one.",
                Card(
                [
                    Topic("⚪", label),
                    Header("Code replaced"),
                    Box(Normal, [Section("A newer code was sent after this one, and only the latest works.")])
                ]));
        }

        var what = forGroup
            ? "This channel now receives the notifications it was added for, posted once for the team."
            : "Lembos messages you here what you chose in your notification settings.";

        return new TeamsMessage(
            forGroup ? "This channel is connected to Lembos." : "Your Teams is connected to Lembos.",
            Card([Topic("✅", label), Header("Connected"), Box(Success, [Section(what)])]));
    }

    /// <summary>The mark beside the topic and the container's style: how it ended, or what it asks.</summary>
    private static (string Mark, string Style) Flag(OwedDelivery delivery) =>
        delivery.Settlement is null
            ? delivery.Severity == "Warning" ? ("🟡", Warning) : ("🔴", Error)
            : delivery.SettlementSeverity switch
            {
                "Success" => ("✅", Success),
                "Error" => ("❌", Error),
                _ => ("⚪", Normal)
            };

    private static JsonObject Card(JsonArray body) => new()
    {
        ["type"] = "AdaptiveCard",
        ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
        ["version"] = "1.5",
        ["body"] = body,
        // The default is a bubble a third of the chat wide, which wraps a notification's title over several lines.
        ["msteams"] = new JsonObject { ["width"] = "Full" }
    };

    private static JsonObject Topic(string mark, string label) =>
        Line($"{mark}  {label.ToUpperInvariant()}", size: "Small", bold: true, subtle: true);

    private static JsonObject Header(string text) => Line(text, size: "Large", bold: true);

    private static JsonObject Section(string text, bool bold = false) => Line(text, bold: bold);

    private static JsonObject Context(string text, bool struck = false) => Line(text, size: "Small", subtle: true, struck: struck);

    private static JsonObject Box(string style, JsonArray items) => new()
    {
        ["type"] = "Container",
        ["style"] = style,
        ["items"] = items
    };

    private static JsonObject OpenInLembos(string link) => new()
    {
        ["type"] = "ActionSet",
        ["actions"] = new JsonArray
        {
            new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = "Open in Lembos", ["url"] = link }
        }
    };

    private static JsonObject Line(string text, string? size = null, bool bold = false, bool subtle = false, bool struck = false)
    {
        var run = new JsonObject { ["type"] = "TextRun", ["text"] = text };

        if (size is not null)
            run["size"] = size;
        if (bold)
            run["weight"] = "Bolder";
        if (subtle)
            run["isSubtle"] = true;
        if (struck)
            run["strikethrough"] = true;

        return new JsonObject { ["type"] = "RichTextBlock", ["inlines"] = new JsonArray { run } };
    }
}
