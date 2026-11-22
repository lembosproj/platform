using System.Text.Json.Nodes;

namespace Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;

/// <summary>A message as Slack takes it: a phone's notification text, the blocks, and the coloured bar.</summary>
internal sealed record SlackMessage(string Text, JsonArray Blocks, JsonArray? Attachments = null);

/// <summary>A notification as Slack shows it, laid out as its email is, and the same once answered (ADR019).</summary>
internal static class SlackMessages
{
    // The theme's colours (LembosTheme), so the bar is the colour the Portal and the email give the same notification.
    private const string Primary = "#5B46E5";
    private const string Success = "#45A557";
    private const string Warning = "#D97706";
    private const string Error = "#E5484D";
    private const string Normal = "#A1A1A1";

    /// <summary>Slack refuses a header longer than this.</summary>
    private const int HeaderMaxLength = 150;

    /// <summary>What Slack shows where blocks cannot be — a phone's notification, a screen reader.</summary>
    public static string Text(OwedDelivery delivery) =>
        delivery.Settlement is { } answered
            ? $"{delivery.Title} — {answered}"
            : $"{delivery.Label}: {delivery.Title}";

    public static SlackMessage Notification(OwedDelivery delivery, string link)
    {
        var (mark, colour) = Flag(delivery);

        var body = new JsonArray();
        if (delivery.Settlement is { } settlement)
        {
            body.Add(Section($"*{Escape(settlement)}*"));
            body.Add(Context($"~{Escape(delivery.Summary)}~"));
        }
        else
        {
            body.Add(Section(Escape(delivery.Summary)));
        }

        body.Add(Section($"*<{link}|Open in Lembos →>*"));
        body.Add(Context(Escape(delivery.SentBecause)));

        return new SlackMessage(
            Text(delivery),
            [Context($"{mark}  *{Escape(delivery.Label.ToUpperInvariant())}*"), Header(delivery.Title)],
            [Bar(colour, body)]);
    }

    /// <summary>The code that connects a channel or a person's Slack, and where to enter it.</summary>
    public static SlackMessage Code(string code, string? groupName)
    {
        var (label, where) = groupName is { } group
            ? ("Connect this channel", $"where this channel was added to {Escape(group)}'s notifications")
            : ("Connect your Slack", "in your Lembos notification settings, to have your notifications sent to you here");

        return new SlackMessage(
            $"Your Lembos connection code is {code}.",
            [Context($":key:  *{label.ToUpperInvariant()}*"), Header(code)],
            [
                Bar(Primary,
                [
                    Section($"Enter this code {where}."),
                    Context("It works for a day. Nothing is sent here until it is entered — if you do not know why you "
                            + "got it, you can ignore it.")
                ])
            ]);
    }

    /// <summary>
    /// A posted code once it connected its destination (success colour), or once a newer code replaced it (grey).
    /// </summary>
    public static SlackMessage CodeSettled(bool forGroup, bool connected)
    {
        var label = forGroup ? "Connect this channel" : "Connect your Slack";

        if (!connected)
        {
            return new SlackMessage(
                "This Lembos connection code was replaced by a newer one.",
                [Context($":white_circle:  *{label.ToUpperInvariant()}*"), Header("Code replaced")],
                [Bar(Normal, [Section("A newer code was sent after this one, and only the latest works.")])]);
        }

        var what = forGroup
            ? "This channel now receives the notifications it was added for, posted once for the team."
            : "Lembos messages you here what you chose in your notification settings.";

        return new SlackMessage(
            forGroup ? "This channel is connected to Lembos." : "Your Slack is connected to Lembos.",
            [Context($":white_check_mark:  *{label.ToUpperInvariant()}*"), Header("Connected")],
            [Bar(Success, [Section(what)])]);
    }

    /// <summary>The mark beside the topic and the bar's colour: how it ended, or what it asks until answered.</summary>
    private static (string Mark, string Colour) Flag(OwedDelivery delivery) =>
        delivery.Settlement is null
            ? delivery.Severity == "Warning" ? (":large_yellow_circle:", Warning) : (":red_circle:", Error)
            : delivery.SettlementSeverity switch
            {
                "Success" => (":white_check_mark:", Success),
                "Error" => (":x:", Error),
                _ => (":white_circle:", Normal)
            };

    private static JsonObject Header(string text) => new()
    {
        ["type"] = "header",
        ["text"] = new JsonObject
        {
            ["type"] = "plain_text",
            ["text"] = text.Length <= HeaderMaxLength ? text : $"{text[..(HeaderMaxLength - 1)]}…",
            ["emoji"] = true
        }
    };

    private static JsonObject Bar(string colour, JsonArray blocks) => new()
    {
        ["color"] = colour,
        ["blocks"] = blocks
    };

    private static JsonObject Section(string markdown) => new()
    {
        ["type"] = "section",
        ["text"] = new JsonObject { ["type"] = "mrkdwn", ["text"] = markdown }
    };

    private static JsonObject Context(string markdown) => new()
    {
        ["type"] = "context",
        ["elements"] = new JsonArray { new JsonObject { ["type"] = "mrkdwn", ["text"] = markdown } }
    };

    /// <summary>The three characters Slack's markup reads as its own, written as Slack asks them to be.</summary>
    internal static string Escape(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
}
