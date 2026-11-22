using Bunit;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A qualified name entered as its namespace and its name.</summary>
[TestClass]
public sealed class QualifiedNameFieldTests : PortalTestContext
{
    // Why: a whole name pasted into the namespace box was joined as typed, with a slash and the empty name after it,
    // and went out as "platform/web-service/": the name read back as "web-service/" and the server refused it, for a
    // slash nobody typed there (found in the AKS install test of 1.0.0-rc.1).
    [TestMethod]
    [DataRow("", "platform/web-service", "platform/web-service")]
    [DataRow("", "platform/", "platform/")]
    [DataRow("old/web-service", "platform/", "platform/web-service")]
    [DataRow("old/web-service", "platform/redis-instance", "platform/redis-instance")]
    public void ASlashInTheNamespace_EndsIt_AndWhatFollowsIsTheName(string before, string typed, string sent) =>
        Assert.AreEqual(sent, Typed(before, typed, box: 0));

    // Why: a name holds no slash, so one typed or pasted into the name box can only be the one between the halves.
    // Kept in the name, it went out to be refused, for punctuation rather than anything the author meant.
    [TestMethod]
    [DataRow("", "platform/web-service", "platform/web-service")]
    [DataRow("old/web-service", "platform/redis-instance", "platform/redis-instance")]
    [DataRow("platform/", "/web-service", "platform/web-service")]
    [DataRow("", "platform/", "platform/")]
    public void ASlashInTheName_StartsIt_AndWhatIsBeforeItIsTheNamespace(string before, string typed, string sent) =>
        Assert.AreEqual(sent, Typed(before, typed, box: 1));

    /// <summary>The value the field sends after <paramref name="typed"/> is entered in one of its two boxes.</summary>
    private string Typed(string before, string typed, int box)
    {
        // Given
        var value = before;
        var cut = Render<QualifiedNameField>(parameters => parameters
            .Add(field => field.Value, before)
            .Add(field => field.ValueChanged, (string changed) => value = changed));

        // When
        cut.FindAll("input")[box].Input(typed);

        // Then
        return value;
    }
}
