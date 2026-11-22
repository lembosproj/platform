using System.Security.Cryptography;
using System.Text;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// The fingerprint a Terraform plan is matched by: the plan half records it, and the apply half applies only a plan
/// made again with the same one (ADR012).
/// </summary>
/// <remarks>
/// It has to change exactly when what would be applied changes. One that changed for nothing would refuse every apply;
/// one that missed a change would let through a plan nobody approved.
/// </remarks>
[TestClass]
public sealed class TerraformPlanFingerprintResolverTests
{
    private static ResourceChange Change(string address, params string[] actions) => new(address, actions);

    // Why: the Orchestrator compares the fingerprint the plan half recorded with the apply half's, and both are worked
    // out here. A definition changed between a plan and its apply would refuse every apply approved before the change,
    // so the definition is pinned: sorted "address:actions" lines, joined by line feeds, SHA-256 in lowercase hex.
    [TestMethod]
    public void TheFingerprint_IsTheDigestOfTheSortedChanges()
    {
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            "aws_s3_bucket.logs:delete,create\nterraform_data.a:create")));

        Assert.AreEqual(
            expected,
            TerraformPlanFingerprintResolver.Of(
                [Change("terraform_data.a", "create"), Change("aws_s3_bucket.logs", "delete", "create")]));
    }

    // Why: Terraform lists resources in an order of its own, which a second plan of the same change need not keep.
    [TestMethod]
    public void TheOrderTheResourcesAreListedIn_DoesNotChangeIt()
    {
        Assert.AreEqual(
            TerraformPlanFingerprintResolver.Of([Change("a.one", "create"), Change("a.two", "update")]),
            TerraformPlanFingerprintResolver.Of([Change("a.two", "update"), Change("a.one", "create")]));
    }

    // Why: a resource the plan leaves as it is, or only reads, changes nothing. A refresh that read one more data source
    // between the plan and the apply would otherwise refuse the apply.
    [TestMethod]
    public void ResourcesThePlanLeavesAlone_DoNotChangeIt()
    {
        Assert.AreEqual(
            TerraformPlanFingerprintResolver.Of([Change("a.one", "create")]),
            TerraformPlanFingerprintResolver.Of(
                [Change("a.one", "create"), Change("a.kept", "no-op"), Change("data.a.read", "read")]));
    }

    // Why: what is done to a resource is what was approved: an update approved is not a replacement, and a replacement
    // that destroys first is not one that creates first.
    [TestMethod]
    public void AChangedAction_ChangesIt()
    {
        var update = TerraformPlanFingerprintResolver.Of([Change("aws_db_instance.main", "update")]);
        var replace = TerraformPlanFingerprintResolver.Of([Change("aws_db_instance.main", "delete", "create")]);
        var createFirst = TerraformPlanFingerprintResolver.Of([Change("aws_db_instance.main", "create", "delete")]);

        Assert.AreNotEqual(update, replace);
        Assert.AreNotEqual(replace, createFirst);
        Assert.AreNotEqual(update, TerraformPlanFingerprintResolver.Of([Change("aws_db_instance.other", "update")]));
    }

    // Why: the plan's step carries the fingerprint the apply is matched with, read from the same document as its counts;
    // a plan that could not be read carries none rather than the fingerprint of an empty plan.
    [TestMethod]
    public void ThePlansStep_CarriesItsFingerprint_AndAnUnreadablePlanNone()
    {
        const string shown =
            """
            {
              "resource_changes": [
                { "address": "terraform_data.b", "change": { "actions": ["no-op"] } },
                { "address": "terraform_data.a", "change": { "actions": ["create"] } }
              ]
            }
            """;

        Assert.AreEqual(
            TerraformPlanFingerprintResolver.Of([Change("terraform_data.a", "create")]),
            TerraformPlanReader.Of(true, shown).Fingerprint);
        Assert.IsNull(TerraformPlanReader.Of(true, "Error: Failed to read the given file").Fingerprint);
    }
}
