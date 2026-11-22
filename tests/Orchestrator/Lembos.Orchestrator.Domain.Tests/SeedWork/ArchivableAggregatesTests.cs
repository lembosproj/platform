using System.Reflection;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class ArchivableAggregatesTests
{
    // Why: the activity map tells a list that a row left or came back by asking the aggregate whether it is
    // archived (ADR013). An aggregate that archives without saying so is announced as merely changed, and the
    // lists of its type stop hearing about rows leaving — silently, since nothing fails.
    [TestMethod]
    public void EveryAggregateThatArchives_SaysWhetherItIsArchived()
    {
        var roots = typeof(Entity).Assembly
            .GetTypes()
            .Where(type => typeof(IAggregateRoot).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false });

        var silent = roots
            .Where(type => type.GetMethod("Archive", BindingFlags.Public | BindingFlags.Instance) is not null)
            .Where(type => !typeof(IArchivable).IsAssignableFrom(type))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsEmpty(silent, $"Aggregates with an Archive that do not implement IArchivable: {string.Join(", ", silent)}.");
    }

    // Why: the other direction — what IsArchived answers has to be what Archive and Restore change, or the
    // map compares the wrong fact.
    [TestMethod]
    public void IsArchived_FollowsArchiveAndRestore()
    {
        var group = new Domain.Aggregates.Organization.Groups.Group("team", null, null, null);
        var actor = Guid.CreateVersion7();

        Assert.IsFalse(group.IsArchived);
        group.Archive(actor);
        Assert.IsTrue(group.IsArchived);
        group.Restore(actor);
        Assert.IsFalse(group.IsArchived);
    }
}
