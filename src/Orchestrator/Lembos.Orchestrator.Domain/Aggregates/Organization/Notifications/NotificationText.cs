namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>
/// What a notification says, cut to the length it is kept at: its inbox entry and each delivery of it alike.
/// </summary>
/// <remarks>
/// Cut here rather than where the text is written, so no caller can save one that is too long. That would fail the
/// commit, and the trigger that owes it would retry without end. Nothing is lost: the full text of a failure stays
/// where the failure keeps it, which is the page the notification opens.
/// </remarks>
internal static class NotificationText
{
    public static string Title(string title) => Cut(title.Trim(), Notification.TitleMaxLength);

    public static string Summary(string? summary) => Cut(summary?.Trim() ?? string.Empty, Notification.SummaryMaxLength);

    public static string Settlement(string settlement) => Cut(settlement.Trim(), Notification.SettlementMaxLength);

    /// <summary>The text whole where it fits, else as much as fits with an ellipsis saying there was more.</summary>
    public static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}
