using Lembos.Core.Execution;
using Lembos.ServiceDefaults.Temporal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Temporalio.Client;
using Temporalio.Converters;

namespace Lembos.Platform.Worker.Tests.Hosting;

/// <summary>
/// How workflow and activity values are written into Temporal's history.
/// </summary>
[TestClass]
public class TemporalPayloadsTests
{
    private static readonly IPayloadConverter Converter = TemporalPayloads.DataConverter.PayloadConverter;

    // Why: a payload stays in workflow history while the workflow runs, and a workflow can run across an upgrade.
    // If an enum were written as its number, renumbering the enum would make the running workflow read a different
    // member, and nothing would fail.
    [TestMethod]
    public void AnEnum_IsWrittenAsItsMembersName_AndReadsBack()
    {
        // Given
        var request = new StartConnectionCheckRequest(ConnectionCheckSubject.BlueprintVersion, Guid.NewGuid());

        // When
        var payload = Converter.ToPayload(request);

        // Then
        Assert.Contains("\"Subject\":\"BlueprintVersion\"", payload.Data.ToStringUtf8());
        Assert.AreEqual(request, Converter.ToValue<StartConnectionCheckRequest>(payload));
    }

    // Why: a caller that connects without the platform's converter writes enums as numbers. Read as numbers, they
    // would map to whatever member has that number now. Refusing them makes the wrong connection fail at once.
    [TestMethod]
    public void AnEnumWrittenAsANumber_IsRefused()
    {
        // Given
        var payload = DataConverter.Default.PayloadConverter.ToPayload(
            new StartConnectionCheckRequest(ConnectionCheckSubject.BlueprintVersion, Guid.NewGuid()));

        // When / Then
        Assert.ThrowsExactly<System.Text.Json.JsonException>(
            () => Converter.ToValue<StartConnectionCheckRequest>(payload));
    }

    private sealed record WithoutEnums(Guid Id, string Name, int? Count, DateTimeOffset At, IReadOnlyList<string> Tags);

    // Why: the converter is meant to change enum encoding and nothing else. If another option differed from the
    // SDK's default, a value without enums would be written differently too, and a workflow started before the
    // change could not read its own history.
    [TestMethod]
    public void AValueWithoutEnums_IsWrittenExactlyAsTheSdksDefaultWritesIt()
    {
        // Given
        var value = new WithoutEnums(Guid.NewGuid(), "café \"north\"", null, DateTimeOffset.UnixEpoch, ["a", "b"]);

        // When
        var ours = Converter.ToPayload(value);
        var sdks = DataConverter.Default.PayloadConverter.ToPayload(value);

        // Then
        Assert.AreEqual(sdks, ours);
    }

    // Why: the Orchestrator, Identity, the Portal and the Worker all connect through AddTemporalClient. If it stopped
    // setting the converter, they would write numbers again while each test of the converter on its own still passed.
    [TestMethod]
    public void TheClientEveryHostRegisters_UsesThePlatformsConverter()
    {
        // Given
        var builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:temporal"] = "temporal:7233" });

        // When
        builder.AddTemporalClient();
        using var services = builder.Services.BuildServiceProvider();

        // Then
        var options = services.GetRequiredService<IOptions<TemporalClientConnectOptions>>().Value;
        Assert.AreSame(TemporalPayloads.DataConverter, options.DataConverter);
    }
}
