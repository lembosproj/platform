using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>
/// How a destination's queue treats releases of one subject, as promotion-time policy sets it (ADR015). The queue itself is
/// read from release workflows when a destination is passed, and is covered with them.
/// </summary>
[TestClass]
public class ReleaseQueueResolverTests
{
    // ── The discipline in force ──

    // Why: without a policy saying otherwise the default must hold, and a policy naming the component must beat one
    // scoped to every component, or a team could never relax the platform's default for itself.
    [TestMethod]
    public void TheNarrowestSettingWins_AndNewestWinsWhereNoneSaysAnything()
    {
        Assert.AreEqual(ReleaseQueueDiscipline.NewestWins, ReleaseQueueResolver.DisciplineOf([]));
        Assert.AreEqual(
            ReleaseQueueDiscipline.Alongside,
            ReleaseQueueResolver.DisciplineOf([(ReleaseQueueDiscipline.InOrder, 1), (ReleaseQueueDiscipline.Alongside, 2)]));
    }

    // Why: two settings equally narrow must decide the same way every time; deploying every release in turn loses
    // nothing anybody meant.
    [TestMethod]
    public void TwoSettingsEquallyNarrow_AreDecidedForInOrder()
    {
        Assert.AreEqual(
            ReleaseQueueDiscipline.InOrder,
            ReleaseQueueResolver.DisciplineOf([(ReleaseQueueDiscipline.NewestWins, 0), (ReleaseQueueDiscipline.InOrder, 0)]));
    }

    // Why: the second step of the tie-break, untested until now. Newest wins skips releases but keeps one at a time on
    // the destination, which Alongside gives up, so of two equally narrow settings Newest wins decides.
    [TestMethod]
    public void TwoSettingsEquallyNarrow_AreDecidedForNewestWinsOverAlongside() =>
        Assert.AreEqual(
            ReleaseQueueDiscipline.NewestWins,
            ReleaseQueueResolver.DisciplineOf([(ReleaseQueueDiscipline.Alongside, 0), (ReleaseQueueDiscipline.NewestWins, 0)]));
}
