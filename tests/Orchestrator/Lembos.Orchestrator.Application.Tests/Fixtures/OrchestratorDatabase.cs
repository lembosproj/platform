using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// A throwaway database per test, backed by SQLite in shared-cache memory.
/// <para>
/// SQLite rather than EF's in-memory provider on purpose: the in-memory provider is not relational, so
/// it silently accepts what Postgres would reject — a duplicate qualified name, a null in a required
/// column, a violated foreign key. Tests that pass against it prove nothing about the mapping. SQLite
/// enforces keys, uniqueness, and nullability, which is most of what these tests exist to check.
/// </para>
/// <para>
/// The connection is held open for the fixture's lifetime because an in-memory SQLite database is
/// destroyed when its last connection closes.
/// </para>
/// </summary>
public sealed class OrchestratorDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public OrchestratorDbContext Context { get; }

    /// <summary>
    /// The open connection this fixture's database lives on. Exposed so a composed container can register a
    /// <see cref="OrchestratorDbContext"/> against the same database — an in-memory SQLite database is
    /// destroyed when its last connection closes, so a second one would be a second, empty database.
    /// </summary>
    public SqliteConnection Connection => _connection;

    public OrchestratorDatabase()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        // Off by default in SQLite, so without this the FK mappings would go unexercised.
        using (var pragma = _connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();
        }

        Context = NewContext();
        Context.Database.EnsureCreated();
    }

    /// <summary>
    /// A second context over the same database, for asserting that a write really landed rather than
    /// reading it back out of the first context's change tracker.
    /// </summary>
    public OrchestratorDbContext NewContext() =>
        new(new DbContextOptionsBuilder<OrchestratorDbContext>()
            .UseSqlite(_connection)
            .EnableSensitiveDataLogging()
            // One value-object instance owned by two navigations is only a warning to EF Core, and the save goes
            // ahead; a later change to it would be written twice. An offset with no order is one too, and a page cut
            // from it can show a row twice or never. Both thrown here, so a test sees what production only logs.
            .ConfigureWarnings(warnings => warnings.Throw(
                CoreEventId.DuplicateDependentEntityTypeInstanceWarning,
                CoreEventId.RowLimitingOperationWithoutOrderByWarning))
            .Options);

    public void Dispose()
    {
        Context.Dispose();
        _connection.Dispose();
    }
}
