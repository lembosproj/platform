using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>The one comparison of what a module was applied with and what it would be applied with now.</summary>
[TestClass]
public class InstanceInputDiffTests
{
    // Why: an instance drifts when its inputs differ. Compared as text, the same value with other spacing or key order
    // would read as drift; a name on one side only must read as new or gone, not as a change from nothing.
    [TestMethod]
    public void EachInput_IsTheSame_Changed_New_OrGone_ComparedAsJson()
    {
        // When
        var compared = InstanceInputDiff.Between(
            """{"size":"small","tags":{"team":"checkout","tier":"2"},"replicas":2,"region":"eu-west-1"}""",
            """{ "tags": { "tier": "2", "team": "checkout" }, "replicas": 3, "size": "small", "zone": "a" }""");

        // Then
        Assert.AreSequenceEqual(
            [
                new InstanceInputDto("region", "\"eu-west-1\"", null, InputChange.Removed),
                new InstanceInputDto("replicas", "2", "3", InputChange.Changed),
                new InstanceInputDto("size", "\"small\"", "\"small\"", InputChange.Same),
                new InstanceInputDto("tags", """{"team":"checkout","tier":"2"}""", """{"tier":"2","team":"checkout"}""", InputChange.Same),
                new InstanceInputDto("zone", null, "\"a\"", InputChange.Added)
            ],
            compared.ToList());
    }

    // Why: the instance's page reads each input by the type its version declares, in the version's order. An input
    // given on neither side had its default applied both times; left out, the page would hide it, and read as changed
    // it would make the instance out of date with nothing to deploy.
    [TestMethod]
    public void DeclaredInputs_ComeFirstInTheirOrder_WithTheirDefinition_AndOneNeverGivenIsTheSame()
    {
        // Given
        InputDefinition[] declared =
        [
            new("size", """{"type":"string"}""", required: true, bindings: [InputBinding.Supplied("", InputProvider.Spec)]),
            new("replicas", """{"type":"number"}""", bindings: [InputBinding.Supplied("", InputProvider.Spec)])
        ];

        // When
        var compared = InstanceInputDiff.Between("""{"size":"small","extra":1}""", """{"size":"large"}""", declared);

        // Then
        Assert.AreSequenceEqual(["size", "replicas", "extra"], compared.Select(input => input.Name).ToList());
        Assert.AreSequenceEqual(
            [InputChange.Changed, InputChange.Same, InputChange.Removed],
            compared.Select(input => input.Change).ToList());
        Assert.AreEqual("""{"type":"number"}""", compared[1].Definition?.TypeSchema);
        Assert.IsNull(compared[1].Applied);
        Assert.IsNull(compared[2].Definition);
    }
}
