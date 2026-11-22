using System.Text.Json;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>
/// How an audit entry's payload is written and read back.
/// </summary>
[TestClass]
public class AuditLogPayloadTests
{
    private sealed record WithAnEnum(ConnectionCheckSubject Subject);

    // Why: an entry is kept for a year or more, and an enum can be renumbered in that time. If the payload held the
    // enum's number, the old entry would then read as a different member, and nothing would fail.
    [TestMethod]
    public void AnEnum_IsWrittenAsItsMembersName_AndReadsBack()
    {
        // Given
        var value = new WithAnEnum(ConnectionCheckSubject.BlueprintVersion);

        // When
        var payload = JsonSerializer.Serialize(value, AuditLog.PayloadJson);

        // Then
        Assert.AreEqual("""{"Subject":"BlueprintVersion"}""", payload);
        Assert.AreEqual(value, JsonSerializer.Deserialize<WithAnEnum>(payload, AuditLog.PayloadJson));
    }

    // Why: a payload written with default options holds numbers. Read as numbers, they would map to whatever member
    // has that number now. Refusing them makes the wrong writer fail at once.
    [TestMethod]
    public void AnEnumWrittenAsANumber_IsRefused()
    {
        // Given
        var payload = JsonSerializer.Serialize(new WithAnEnum(ConnectionCheckSubject.BlueprintVersion));

        // When / Then
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<WithAnEnum>(payload, AuditLog.PayloadJson));
    }
}
