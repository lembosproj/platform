using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

[TestClass]
public class AuditPeriodsTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);

    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    // Why: the window is the reader's calendar days. Computed in the server's zone, a reader in Berlin asking
    // about the 5th got a window starting at 02:00 their time and ending two hours into the 6th.
    [TestMethod]
    public void TheWindow_IsWholeDaysInTheReadersZone()
    {
        var (from, to) = AuditPeriods.Window(new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 5), Berlin);

        Assert.AreEqual(new DateTimeOffset(2026, 10, 4, 22, 0, 0, TimeSpan.Zero), from!.Value.ToUniversalTime());
        Assert.AreEqual(
            new DateTimeOffset(2026, 10, 5, 22, 0, 0, TimeSpan.Zero).AddMicroseconds(-1),
            to!.Value.ToUniversalTime());
    }

    // Why: "Last 7 days" on the log and on an Audit tab must be the same seven days — today and the six before.
    [TestMethod]
    public void ANamedSpan_IsWrittenAsItsFirstDay_AndReadBackAsTheSameChoice()
    {
        var (from, to) = AuditPeriods.SpanOf("7", Today);

        Assert.AreEqual(new DateOnly(2026, 9, 29), from);
        Assert.IsNull(to);
        Assert.AreEqual("7", AuditPeriods.ValueOf(from, to, Today));
    }

    [TestMethod]
    public void ARangeOfItsOwn_IsTheCustomChoice_NamedByItsDays()
    {
        DateOnly from = new(2026, 10, 1), to = new(2026, 10, 3);

        Assert.AreEqual(AuditPeriods.Custom, AuditPeriods.ValueOf(from, to, Today));
        Assert.AreEqual("1 Oct – 3 Oct", AuditPeriods.Options(from, to, Today)[^1].Item2);
    }

    [TestMethod]
    public void TheUrlsDates_RoundTrip_AndAnythingElseIsNoDate()
    {
        Assert.AreEqual("2026-10-05", AuditPeriods.Format(Today));
        Assert.AreEqual(Today, AuditPeriods.Parse("2026-10-05"));
        Assert.IsNull(AuditPeriods.Parse("last tuesday"));
    }

    // Why: where the platform removes entries past an age, a span reaching before the first day it still holds would
    // answer "nothing happened" about days that did happen. Such a span is not offered.
    [TestMethod]
    public void ASpanReachingBeforeTheFirstDayKept_IsNotOffered()
    {
        var offered = AuditPeriods.Options(null, null, Today, earliest: Today.AddDays(-40)).Select(option => option.Item1);

        Assert.AreSequenceEqual(new[] { "1", "7", "30", AuditPeriods.Custom }, offered.ToArray());
        Assert.HasCount(5, AuditPeriods.Options(null, null, Today));
    }
}
