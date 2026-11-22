using System.Text.Json;
using System.Text.Json.Serialization;
using Temporalio.Converters;

namespace Lembos.ServiceDefaults.Temporal;

/// <summary>
/// How every client and worker in the platform turns workflow and activity values into Temporal payloads.
/// </summary>
/// <remarks>
/// The SDK's default, with one change: an enum is written as its member's name, not its number. A payload stays
/// in workflow history for as long as the workflow runs, and a workflow can run across an upgrade. If enums were
/// numbers, renumbering one would make a running workflow read a different member than the one that was sent, and
/// nothing would fail. Numbers are refused on read, so a caller that does not use this converter fails at once
/// instead of being read as some other member. See ADR007.
/// <para>
/// Every other JSON option keeps its System.Text.Json default, as in the SDK's own converter, so enum encoding is
/// the only difference.
/// </para>
/// </remarks>
public static class TemporalPayloads
{
    /// <summary>The data converter every Temporal connection in the platform uses.</summary>
    public static DataConverter DataConverter { get; } =
        DataConverter.Default with
        {
            PayloadConverter = new DefaultPayloadConverter(new JsonSerializerOptions
            {
                Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
            })
        };
}
