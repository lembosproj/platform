using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Whether the committed migration still describes the model.
/// </summary>
/// <remarks>
/// Nothing else here reads Identity's migrations, so a model change committed without a migration of
/// its own — a new Identity schema version, an OpenIddict upgrade that adds a column — is first
/// noticed when the Identity Server refuses to migrate at startup, and the Data Protection key ring it reads
/// from one of those tables fails with it.
/// </remarks>
[TestClass]
public class MigrationSnapshotTests
{
    // Why: the design-time factory is what `dotnet ef` generates from, and it carries the two things the host
    // otherwise supplies — the Identity store schema version and the OpenIddict entity sets. Comparing its
    // model with the snapshot needs no database; the placeholder connection string is never opened.
    [TestMethod]
    public void TheModelHasNoChangesMissingFromTheMigration()
    {
        using var context = new ApplicationDbContextFactory().CreateDbContext([]);

        Assert.IsFalse(
            context.Database.HasPendingModelChanges(),
            "ApplicationDbContext has changes the migration snapshot does not. Add a migration "
            + "(see .claude/skills/ef-migrations/SKILL.md) and commit it with the model change.");
    }
}
