using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// What a plan's step says it found, read from <c>show -json</c> the way Terraform's own summary line counts it — the
/// line a reader sees in the transcript beside the counts.
/// </summary>
[TestClass]
public sealed class TerraformPlanReaderTests
{
    /// <summary>
    /// The counts alone: what the plan's fingerprint is, is <see cref="TerraformPlanFingerprintResolverTests"/>'s, and
    /// what it lists is the listing tests' below.
    /// </summary>
    private static PlanFindings Counts(PlanFindings changes) => changes with { Fingerprint = null, Changes = null, Omitted = 0 };

    private static string Plan(params string[][] actions) =>
        $$"""
          {
            "format_version": "1.2",
            "resource_changes": [{{string.Join(",", actions.Select((listed, index) => $$"""
              { "address": "terraform_data.r{{index}}", "mode": "managed", "change": { "actions": [{{string.Join(",", listed.Select(action => $"\"{action}\""))}}] } }
              """))}}]
          }
          """;

    // Why: a replacement is one to add and one to destroy in Terraform's own line; counted as a change, the step would
    // say nothing is destroyed while the transcript beside it says a database is.
    [TestMethod]
    public void AReplacement_CountsOnceToAdd_AndOnceToDestroy()
    {
        var changes = TerraformPlanReader.Of(true, Plan(["delete", "create"], ["create", "delete"]));

        Assert.AreEqual(new PlanFindings(true, 2, 0, 2), Counts(changes));
    }

    [TestMethod]
    public void EachAction_CountsWhereTerraformsLineDoes()
    {
        var changes = TerraformPlanReader.Of(
            true, Plan(["create"], ["update"], ["delete"], ["no-op"], ["read"], ["forget"], ["update"]));

        Assert.AreEqual(new PlanFindings(true, 1, 2, 1), Counts(changes));
    }

    // Why: an output that would change is a change the exit code reports and no resource count shows, so whether there
    // are changes is never taken from the counts.
    [TestMethod]
    public void WhetherThereAreChanges_IsTheExitCodes()
    {
        Assert.AreEqual(new PlanFindings(true, 0, 0, 0), Counts(TerraformPlanReader.Of(true, Plan(["no-op"]))));
        Assert.AreEqual(
            new PlanFindings(false, 0, 0, 0), Counts(TerraformPlanReader.Of(false, """{ "format_version": "1.2" }""")));
    }

    // Why: a plan that could not be shown still planned; its step records what the exit code said, and leaves the
    // counts and the fingerprint unsaid rather than saying nothing would be touched.
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("Error: Failed to read the given file as a state or plan file")]
    [DataRow("""{ "resource_changes": "not a list" }""")]
    public void APlanThatCouldNotBeRead_CountsNothing(string? shown)
    {
        Assert.AreEqual(new PlanFindings(true, null, null, null), TerraformPlanReader.Of(true, shown));
    }

    // Why: a reader compares a preview with its update resource by resource. A resource the plan only reads, or leaves
    // as it is, is not one it changes, as Terraform's own summary does not count it.
    [TestMethod]
    public void EachResourceItWouldActOn_IsListedByAddress_WithWhatItDoes()
    {
        var changes = TerraformPlanReader.Of(true, Plan(["update"], ["delete", "create"], ["read"], ["create"], ["no-op"]));

        CollectionAssert.AreEqual(
            new List<PlannedChange>
            {
                new("terraform_data.r0", ChangeAction.Update),
                new("terraform_data.r1", ChangeAction.Replace),
                new("terraform_data.r3", ChangeAction.Create)
            },
            changes.Changes!.ToList());
        Assert.AreEqual(0, changes.Omitted);
    }

    // Why: a plan of thousands of resources would make every read of its workflow as large. The list stops at a bound,
    // and says how many more there are, so the counts still add up.
    [TestMethod]
    public void APlanLargerThanTheList_NamesTheFirstByAddress_AndCountsTheRest()
    {
        var actions = Enumerable.Range(0, PlannedChangeList.MaxListed + 5).Select(_ => new[] { "create" }).ToArray();

        var changes = TerraformPlanReader.Of(true, Plan(actions));

        Assert.HasCount(PlannedChangeList.MaxListed, changes.Changes!);
        Assert.AreEqual(5, changes.Omitted);
        Assert.AreEqual(PlannedChangeList.MaxListed + 5, changes.Add);
    }
    // Why: Terraform plans an import as a no-op. Read as one, the import a person adopted would be left out of the
    // plan's list and its fingerprint, and approval would not see what it agrees to.
    [TestMethod]
    public void AnImport_IsListed_AndCountsInTheFingerprint()
    {
        const string importing = """
            {"resource_changes":[{"address":"module.this.azurerm_subnet.a","change":{"actions":["no-op"],"importing":{"id":"/subscriptions/s/subnets/a"}}}]}
            """;
        const string noOp = """
            {"resource_changes":[{"address":"module.this.azurerm_subnet.a","change":{"actions":["no-op"]}}]}
            """;

        var imported = TerraformPlanReader.Of(true, importing);

        Assert.AreEqual(ChangeAction.Import, imported.Changes!.Single().Action);
        Assert.AreNotEqual(TerraformPlanReader.Of(true, noOp).Fingerprint, imported.Fingerprint);
    }

    // Why: an adopted resource a person asked to replace is destroyed and made again. Listed as an import, approval
    // would agree to a destroy it was not shown.
    [TestMethod]
    public void AnImportThatIsAlsoReplaced_IsListedAsAReplacement()
    {
        const string replacing = """
            {"resource_changes":[{"address":"module.this.azurerm_subnet.a","change":{"actions":["delete","create"],"importing":{"id":"/subscriptions/s/subnets/a"}}}]}
            """;

        var replaced = TerraformPlanReader.Of(true, replacing);

        Assert.AreEqual(ChangeAction.Replace, replaced.Changes!.Single().Action);
        Assert.AreEqual(1, replaced.Destroy);
    }

    [TestMethod]
    public void AnImportThatAlsoUpdates_IsListedAsAnUpdate()
    {
        const string updating = """
            {"resource_changes":[{"address":"module.this.azurerm_subnet.a","change":{"actions":["update"],"importing":{"id":"/subscriptions/s/subnets/a"}}}]}
            """;

        Assert.AreEqual(ChangeAction.Update, TerraformPlanReader.Of(true, updating).Changes!.Single().Action);
    }
}
