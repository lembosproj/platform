using System.Globalization;
using Lembos.Components.Services;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The When filter of the entity's Audit tab and of the audit log: what its choices mean, how they are written in the
/// URL, and the window of instants they ask the server for.
/// </summary>
/// <remarks>
/// The choices are whole days in the <em>reader's</em> calendar, counted back from the start of the reader's today,
/// with today included. So "Last 7 days" means the last seven calendar days, wherever the reader is. The server's
/// calendar is the wrong one. For a reader east of the server, "Today" would start hours after their midnight, and a
/// range that ends yesterday would leave out the evening they are asking about.
/// <para>
/// The URL holds dates, <c>from=2026-10-01&amp;to=2026-10-05</c>, not a span, so a link keeps naming the same days.
/// An offset would move with the time the link is opened. The class is shared, so the same pill on the two views
/// cannot mean two different windows.
/// </para>
/// <para>
/// Where the platform removes entries after an age, no choice reaches back before the first day that still has
/// entries. A span that would reach further is not offered, and the calendar stops there. Asking for days that the
/// trail no longer holds would answer "nothing happened" about days when things did happen.
/// </para>
/// </remarks>
public static class AuditPeriods
{
    public const string FromParam = "from";
    public const string ToParam = "to";

    /// <summary>The choice that opens the calendar, so the reader can pick a range of their own.</summary>
    public const string Custom = "custom";

    private static readonly int[] Spans = [1, 7, 30, 90];

    /// <summary>The reader's today.</summary>
    public static DateOnly Today(BrowserTimeProvider time) =>
        DateOnly.FromDateTime(time.ToLocal(time.GetUtcNow()).DateTime);

    /// <summary>
    /// The first of the reader's days that the trail still holds, from the moment the server says the trail reaches
    /// back to. Null where the trail keeps everything.
    /// </summary>
    public static DateOnly? Earliest(DateTimeOffset? since, BrowserTimeProvider time) =>
        since is { } at ? DateOnly.FromDateTime(time.ToLocal(at).DateTime) : null;

    /// <summary>The first day of a span of <paramref name="days"/> ending <paramref name="today"/>.</summary>
    public static DateOnly Since(int days, DateOnly today) => today.AddDays(-(Math.Max(days, 1) - 1));

    public static DateOnly? Parse(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;

    public static string? Format(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Which choice the dates in the URL match: a named span back from today, or a custom range.</summary>
    public static string? ValueOf(DateOnly? from, DateOnly? to, DateOnly today) =>
        (from, to) switch
        {
            (null, null) => null,
            ({ } start, null) when Spans.Contains(today.DayNumber - start.DayNumber + 1) =>
                (today.DayNumber - start.DayNumber + 1).ToString(CultureInfo.InvariantCulture),
            _ => Custom
        };

    /// <summary>The choices. Once a range is applied, the last choice names it: "When: 3 Oct – 5 Oct".</summary>
    /// <param name="earliest">The first day the trail holds. A span that reaches before it is not offered.</param>
    public static IReadOnlyList<(string, string)> Options(
        DateOnly? from,
        DateOnly? to,
        DateOnly today,
        DateOnly? earliest = null) =>
    [
        .. Spans
            .Where(days => days == 1 || earliest is not { } first || Since(days, today) >= first)
            .Select(days => (days.ToString(CultureInfo.InvariantCulture), days == 1 ? "Today" : $"Last {days} days")),
        (Custom, (from, to) switch
        {
            ({ } start, { } end) => $"{start:d MMM} – {end:d MMM}",
            ({ } start, null) when ValueOf(from, to, today) == Custom => $"Since {start:d MMM}",
            (null, { } end) => $"Until {end:d MMM}",
            _ => "Custom range…"
        })
    ];

    /// <summary>The URL's dates for a named span, or none for "any time".</summary>
    public static (DateOnly? From, DateOnly? To) SpanOf(string? value, DateOnly today) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
            ? (Since(days, today), null)
            : (null, null);

    /// <summary>
    /// The instants the server is asked for, both inclusive. The window runs from the reader's midnight at the start
    /// of the first day to the last moment before the midnight that ends the last day. So the day that "to" names is
    /// included whole, and the next day is not.
    /// </summary>
    /// <remarks>One microsecond short, not one tick: the store keeps microseconds, and a tick would round up.</remarks>
    public static (DateTimeOffset? From, DateTimeOffset? To) Window(DateOnly? from, DateOnly? to, TimeZoneInfo zone) =>
        (from is { } start ? StartOf(start, zone) : null,
            to is { } end ? StartOf(end.AddDays(1), zone).AddMicroseconds(-1) : null);

    private static DateTimeOffset StartOf(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
    }
}
