using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// Whether the committed migration still describes the model.
/// </summary>
/// <remarks>
/// Every other test builds its schema from the model — <c>EnsureCreated</c> on SQLite — so none of them reads
/// the migrations at all. A model change committed without a migration of its own passes all of
/// them, and is first noticed when the Orchestrator refuses to migrate at startup.
/// </remarks>
[TestClass]
public class MigrationSnapshotTests
{
    // Why: the design-time factory is what `dotnet ef` generates from, so comparing its model with the
    // snapshot answers "would generating now produce a different migration" without a database — the
    // comparison is model against snapshot, and the placeholder connection string is never opened.
    [TestMethod]
    public void TheModelHasNoChangesMissingFromTheMigration()
    {
        using var context = new OrchestratorDbContextFactory().CreateDbContext([]);

        Assert.IsFalse(
            context.Database.HasPendingModelChanges(),
            "OrchestratorDbContext has changes the migration snapshot does not. Add a migration "
            + "(see .claude/skills/ef-migrations/SKILL.md) and commit it with the model change.");
    }
}
