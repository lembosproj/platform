using System.Globalization;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// That the audit log answers a window given in the reader's own offset.
/// </summary>
/// <remarks>
/// Against the deployed pair because the failure is Npgsql's: it refuses to write a <c>DateTimeOffset</c> with a
/// non-zero offset to a <c>timestamptz</c> parameter, and the in-memory database the read-store tests use takes
/// one without complaint. A reader east of UTC picking any When filter sends exactly that.
/// </remarks>
[TestClass]
public class AuditLogWindowTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string CreateGroup = """
        mutation CreateGroup($input: CreateGroupInput!) {
          createGroup(input: $input) { group { id } errors { __typename ... on Error { message } } }
        }
        """;

    private const string AuditLog = """
        query AuditLog($entityId: UUID, $from: DateTime, $to: DateTime) {
          auditLog(entityId: $entityId, from: $from, to: $to, first: 10) { totalCount }
        }
        """;

    // Why: every When filter from a reader outside UTC failed the whole query, so the Audit tab and the audit
    // log showed an error for any period at all — and no test reached Postgres to see it.
    [TestMethod]
    [DataRow("+02:00")]
    [DataRow("+05:30")]
    [DataRow("-07:00")]
    public async Task AWindowInAnyOffset_FindsWhatHappenedInIt(string offset)
    {
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);

        var created = await PlatformCalls.GraphQlAsync(
            token, CreateGroup, new { input = new { name = $"audit-{Guid.CreateVersion7():N}"[..24] } },
            TestContext.CancellationToken);
        PlatformCalls.AssertMade(created);
        var groupId = created.GetProperty("data").GetProperty("createGroup").GetProperty("group").GetProperty("id").GetGuid();

        var zone = TimeSpan.Parse(offset.TrimStart('+'), CultureInfo.InvariantCulture);
        var now = DateTimeOffset.UtcNow.ToOffset(zone);

        var response = await PlatformCalls.GraphQlAsync(
            token,
            AuditLog,
            new
            {
                entityId = groupId,
                from = now.AddHours(-1).ToString("O", CultureInfo.InvariantCulture),
                to = now.AddHours(1).ToString("O", CultureInfo.InvariantCulture)
            },
            TestContext.CancellationToken);

        Assert.IsEmpty(PlatformCalls.ErrorCodesOf(response), response.ToString());
        Assert.IsGreaterThanOrEqualTo(1,
            response.GetProperty("data").GetProperty("auditLog").GetProperty("totalCount").GetInt32(),
            response.ToString());
    }
}
