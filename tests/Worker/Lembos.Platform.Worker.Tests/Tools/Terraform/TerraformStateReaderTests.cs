using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// What a deployment left standing, read from its state as <c>show -json</c> renders it: each resource Terraform
/// manages, with what it holds.
/// </summary>
[TestClass]
public sealed class TerraformStateReaderTests
{
    // Why: What stands shows what the deployment left, resource by resource, in every module. A value the state marks
    // sensitive must never leave the worker, or everyone who reads the instance would see it.
    [TestMethod]
    public void TheState_ListsEachManagedResourceInEveryModule_AndKeepsNoSensitiveValue()
    {
        // Given
        const string State = """
            { "format_version": "1.0", "values": { "root_module": {
              "resources": [
                { "address": "aws_s3_bucket.logs", "mode": "managed",
                  "values": { "bucket": "logs", "acl": null }, "sensitive_values": {} },
                { "address": "data.aws_caller_identity.this", "mode": "data", "values": { "account_id": "1" } }
              ],
              "child_modules": [ { "resources": [
                { "address": "module.db.aws_db_instance.this", "mode": "managed",
                  "values": { "engine": "postgres", "password": "s3cret" }, "sensitive_values": { "password": true } }
              ] } ] } } }
            """;

        // When
        var (listed, omitted) = TerraformStateReader.Standing(State)!.Value;

        // Then
        Assert.AreEqual(0, omitted);
        Assert.AreSequenceEqual(
            ["aws_s3_bucket.logs", "module.db.aws_db_instance.this"], listed.Select(resource => resource.Address).ToList());
        Assert.AreEqual("""{"bucket":"logs"}""", listed[0].Values);
        Assert.AreEqual("""{"engine":"postgres"}""", listed[1].Values);
        Assert.AreSequenceEqual(["password"], listed[1].Sensitive!.ToList());
        Assert.IsNull(listed[1].Kubernetes);
    }

    // Why: Terraform writes a resource's marks as true, not as an object, when its whole value is sensitive. Read as no
    // marks, every value of that resource would leave the worker and be shown to everyone who reads the instance.
    [TestMethod]
    public void AResourceMarkedSensitiveAsAWhole_KeepsNoValue()
    {
        // Given
        const string State = """
            { "format_version": "1.0", "values": { "root_module": { "resources": [
              { "address": "random_password.db", "mode": "managed",
                "values": { "length": 32, "result": "s3cret" }, "sensitive_values": true }
            ] } } }
            """;

        // When
        var resource = TerraformStateReader.Standing(State)!.Value.Listed.Single();

        // Then
        Assert.AreEqual("{}", resource.Values);
        Assert.AreSequenceEqual(["length", "result"], resource.Sensitive!.ToList());
    }

    // Why: a state with nothing in it is rendered with no values at all. It is a state that holds nothing, which What
    // stands says, never one that could not be read.
    [TestMethod]
    public void AnEmptyState_HoldsNothing_AndADocumentThatIsNotOneIsUnread()
    {
        Assert.IsEmpty(TerraformStateReader.Standing("""{ "format_version": "1.0" }""")!.Value.Listed);
        Assert.IsNull(TerraformStateReader.Standing("not json"));
        Assert.IsNull(TerraformStateReader.Standing(null));
    }

    // Why: one report keeps a bounded amount, or a large module would fill its step's record. Past the bound a resource
    // is still named, without its values; past the count, it is counted.
    [TestMethod]
    public void WhatStands_IsBoundedAsAReportKeepsIt()
    {
        // Given
        var large = new string('x', PlannedChangeList.MaxValues - 20);
        var resources = Enumerable.Range(0, PlannedChangeList.MaxListed + 3)
            .Select(index => new StandingResource($"aws_s3_bucket.b{index:D3}", $$"""{"v":"{{large}}"}"""));

        // When
        var (listed, omitted) = StandingResource.Bounded(resources);

        // Then
        Assert.HasCount(PlannedChangeList.MaxListed, listed);
        Assert.AreEqual(3, omitted);
        Assert.IsNotNull(listed[0].Values);
        Assert.IsNull(listed[^1].Values);
        Assert.IsLessThanOrEqualTo(PlannedChangeList.MaxValuesInAll, listed.Sum(resource => resource.Values?.Length ?? 0));
    }
}
