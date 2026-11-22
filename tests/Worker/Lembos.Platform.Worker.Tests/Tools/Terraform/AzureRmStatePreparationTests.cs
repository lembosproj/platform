using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// Where a level keeping its state in Azure keeps it, as preparation resolves it from its subscription: every name
/// given, and refused before it runs where it cannot be kept (ADR011).
/// </summary>
[TestClass]
public class AzureRmStatePreparationTests
{
    private const string Subscription = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d";

    private static readonly GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_Report_ToolContext_State_AzureRmState State =
        new(TerraformStateType.AzureRm, "azure", "platform");

    private static GetExecutionTargetForToolWork_ExecutionTarget_AzureSubscriptionTarget Target(
        GetExecutionTargetForToolWork_ExecutionTarget_StateStorage_AzureStateStorage? storage, string? emulatorUrl = null) =>
        new(Guid.CreateVersion7(), "platform/azure-prod", "azure", ExecutionTargetType.AzureSubscription,
            ExecutionTargetStatus.Active, true, emulatorUrl, Subscription, AzureCloud.UsGovernment, storage);

    private static GetExecutionTargetForToolWork_ExecutionTarget_StateStorage_AzureStateStorage Storage(
        string location, string? resourceGroup, string? storageAccount, string? container) =>
        new(location, resourceGroup, storageAccount, container);

    // Why: a subscription that names only a location still keeps every level's state in one place, found again by every
    // run: the platform's names are the subscription's own.
    [TestMethod]
    public void NamesTheSubscriptionLeftOut_AreThePlatforms_AndTheKeyIsTheLevelsAddress()
    {
        // When
        var made = ModulePreparer.AzureRmState(
            "payments/de/eks", "platform", Subscription, AzureCloud.UsGovernment, Storage("usgovvirginia", null, null, null));
        var named = ModulePreparer.AzureRmState(
            "payments/de/eks", null, Subscription, AzureCloud.Public, Storage("westeurope", "tfstate-rg", "acmetfstate", "levels"));

        // Then
        Assert.AreEqual(
            (AzureStateStore.DefaultResourceGroup, AzureStateStore.AccountFor(Subscription), AzureStateStore.DefaultContainer, "usgovernment"),
            (made.ResourceGroup, made.StorageAccount, made.Container, made.Cloud));
        Assert.AreEqual("platform/payments/de/eks.tfstate", made.Key);
        Assert.AreEqual(("tfstate-rg", "acmetfstate", "levels", "westeurope", "public"),
            (named.ResourceGroup, named.StorageAccount, named.Container, named.Location, named.Cloud));
        Assert.AreEqual("payments/de/eks.tfstate", named.Key);
    }

    // Why: state holds every attribute of what was built, so where it is kept is chosen, never guessed. A subscription
    // that says no location refuses it before anything is made.
    [TestMethod]
    public void ASubscriptionSayingNoLocation_IsRefused_BeforeItRuns()
    {
        var refusal = ModulePreparer.AzureRefusal(State, Target(storage: null));

        Assert.Contains("says no location", refusal!);
        Assert.Contains("platform/azure-prod", refusal!);
    }

    // Why: the azurerm backend reaches a blob only at its account's address in Azure, which against an emulator would
    // be Azure itself; refused, as azuread is, rather than sent to somebody else's storage.
    [TestMethod]
    public void AnEmulatedSubscription_IsRefused_ForStateInAzure_AndOnlyForThat()
    {
        // Given
        var target = Target(new("westeurope", null, null, null), "https://floci-az.acme.test:4578");

        // When
        var refusal = ModulePreparer.AzureRefusal(State, target);

        // Then
        Assert.Contains("emulator", refusal!);
        Assert.IsNull(ModulePreparer.AzureRefusal(
            new GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_Report_ToolContext_State_PlatformState(TerraformStateType.Platform),
            target));
        Assert.IsNull(ModulePreparer.AzureRefusal(State, Target(new("westeurope", null, null, null))));
    }

    // Why: the backend takes a secret by its file, and turns the Azure CLI off, only from 1.11 in both tools; an earlier
    // pinned version refuses those settings at init, after the storage was already made.
    [TestMethod]
    public void AToolBefore111_IsRefused_ForStateInAzure_NamingTheVersionToPin()
    {
        // When
        var terraform = ModulePreparer.AzureVersionRefusal(State, BlueprintToolType.Terraform, "1.9.5");
        var openTofu = ModulePreparer.AzureVersionRefusal(State, BlueprintToolType.OpenTofu, "1.10.7");

        // Then
        Assert.Contains("Pin Terraform 1.11 or later", terraform!);
        Assert.Contains("pins 1.10.7", openTofu!);
        Assert.IsNull(ModulePreparer.AzureVersionRefusal(State, BlueprintToolType.Terraform, "1.11.0"));
        Assert.IsNull(ModulePreparer.AzureVersionRefusal(State, BlueprintToolType.OpenTofu, "1.13.9"));
        Assert.IsNull(ModulePreparer.AzureVersionRefusal(
            new GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_Report_ToolContext_State_PlatformState(TerraformStateType.Platform),
            BlueprintToolType.Terraform, "1.9.5"));
    }
}
