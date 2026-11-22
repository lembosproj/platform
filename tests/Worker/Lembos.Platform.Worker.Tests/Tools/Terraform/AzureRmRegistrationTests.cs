using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// The variable that stops <c>azurerm</c> registering resource providers, chosen from the release init installed
/// (ADR011).
/// </summary>
[TestClass]
public class AzureRmRegistrationTests
{
    private static string LockFile(string registry, string version) => $$"""
        # This file is maintained automatically by "terraform init".
        # Manual edits may be lost in future updates.

        provider "registry.terraform.io/azure/azapi" {
          version     = "2.4.0"
          constraints = "~> 2.0"
          hashes = [
            "h1:abc=",
          ]
        }

        provider "{{registry}}/hashicorp/azurerm" {
          version     = "{{version}}"
          constraints = "~> {{version[0]}}.0"
          hashes = [
            "h1:def=",
            "zh:0123456789abcdef",
          ]
        }
        """;

    // Why: 3.x registers about 68 resource providers unless told not to, and a principal scoped to a resource group
    // is refused each one, so the plan fails (found on AKS with Azure/terraform-azurerm-network 5.2.0).
    [TestMethod]
    public void Release3_SkipsRegistration()
    {
        var setting = AzureRmRegistration.Setting(LockFile("registry.terraform.io", "3.117.1"));

        Assert.AreEqual(new KeyValuePair<string, string>("ARM_SKIP_PROVIDER_REGISTRATION", "true"), setting);
    }

    // Why: 4.x refuses to start when it is given both variables, and reports the 3.x one as deprecated.
    [TestMethod]
    public void Release4_RegistersNone()
    {
        var setting = AzureRmRegistration.Setting(LockFile("registry.terraform.io", "4.81.0"));

        Assert.AreEqual(new KeyValuePair<string, string>("ARM_RESOURCE_PROVIDER_REGISTRATIONS", "none"), setting);
    }

    [TestMethod]
    public void Release5_NeedsNothing_ItRegistersNoneByDefault()
    {
        Assert.IsNull(AzureRmRegistration.Setting(LockFile("registry.terraform.io", "5.14.0")));
    }

    [TestMethod]
    public void OpenTofusRegistry_IsReadToo()
    {
        Assert.AreEqual(new Version(3, 117, 1), AzureRmRegistration.InstalledVersion(LockFile("registry.opentofu.org", "3.117.1")));
    }

    [TestMethod]
    public void ALockFileWithoutAzureRm_NeedsNothing()
    {
        const string onlyAzapi = """
            provider "registry.terraform.io/azure/azapi" {
              version     = "2.4.0"
              constraints = "~> 2.0"
            }
            """;

        Assert.IsNull(AzureRmRegistration.Setting(onlyAzapi));
    }
}
