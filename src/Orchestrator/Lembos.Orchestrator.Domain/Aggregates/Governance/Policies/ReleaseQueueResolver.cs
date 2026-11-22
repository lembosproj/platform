using Lembos.Core.Governance;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// How a destination's queue treats releases of one subject, as promotion-time policy sets it (ADR015). The queue
/// itself is read from release workflows when a destination is passed.
/// </summary>
public static class ReleaseQueueResolver
{
    /// <summary>
    /// The discipline the narrowest of several settings asks for. Newest-wins where no setting says anything.
    /// </summary>
    /// <remarks>
    /// Between two settings that are equally narrow, in order wins over newest-wins, and newest-wins over alongside.
    /// </remarks>
    public static ReleaseQueueDiscipline DisciplineOf(
        IEnumerable<(ReleaseQueueDiscipline Discipline, int Specificity)> settings) =>
        settings
            .OrderByDescending(setting => setting.Specificity)
            .ThenBy(setting => setting.Discipline switch
            {
                ReleaseQueueDiscipline.InOrder => 0,
                ReleaseQueueDiscipline.NewestWins => 1,
                _ => 2
            })
            .Select(setting => (ReleaseQueueDiscipline?)setting.Discipline)
            .FirstOrDefault() ?? ReleaseQueueDiscipline.NewestWins;
}
