using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

[TestClass]
public sealed class TerraformPlanArgumentsTests
{
    // Why: a resource adopted to be replaced is replaced only because the plan says so. Without the argument, the plan
    // imports it as it stands, and the broken resource a failed create left stays (ADR012).
    [TestMethod]
    public void AResourceToReplace_IsNamedToThePlan_OnePerAddress()
    {
        var arguments = TerraformCli.PlanArguments(
            "plan.tfplan", destroy: false, refreshOnly: false, ["module.this.azurerm_subnet.a", "module.this.azurerm_subnet.b"]);

        CollectionAssert.IsSubsetOf(
            new[] { "-replace=module.this.azurerm_subnet.a", "-replace=module.this.azurerm_subnet.b" }, arguments);
    }

    [TestMethod]
    public void NothingToReplace_AddsNoReplaceArgument()
    {
        var arguments = TerraformCli.PlanArguments("plan.tfplan", destroy: false, refreshOnly: false, []);

        Assert.IsFalse(arguments.Any(argument => argument.StartsWith("-replace", StringComparison.Ordinal)));
    }
}
