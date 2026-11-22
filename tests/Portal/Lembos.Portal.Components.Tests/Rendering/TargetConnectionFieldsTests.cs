using Bunit;
using Lembos.Portal.Components.Platform.ExecutionTargets;
using Lembos.Portal.Components.Platform.ExecutionTargets.Dialogs;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A target's connection fields as the register sheet renders them: where its levels keep their state is said when it
/// is registered, not only by an edit afterwards.
/// </summary>
[TestClass]
public class TargetConnectionFieldsTests : PortalTestContext
{
    // Why: a subscription keeps no state in Azure until a location is said. Left to an edit, a newly registered
    // subscription refused every level keeping its state there, and its register sheet never offered the field.
    [TestMethod]
    public void ASubscriptionBeingRegistered_SaysWhereItsStateIsKept()
    {
        // Given
        Render<MudPopoverProvider>();

        // When
        var fields = Render<AzureSubscriptionConnectionFields>(parameters => parameters
            .Add(field => field.Draft, new AzureSubscriptionConnectionDraft()));

        // Then
        Assert.Contains("State location", fields.Markup);
        Assert.Contains("Storage account", fields.Markup);
    }

    // Why: an operator who keeps state in a bucket of their own names it when the account is registered. Left to an
    // edit, a run between the two would make a bucket of its own and keep state there.
    [TestMethod]
    public void AnAccountBeingRegistered_SaysWhichBucketItsStateIsKeptIn()
    {
        // Given
        Render<MudPopoverProvider>();

        // When
        var fields = Render<AwsAccountConnectionFields>(parameters => parameters
            .Add(field => field.Draft, new AwsAccountConnectionDraft()));

        // Then
        Assert.Contains("State bucket", fields.Markup);
        Assert.Contains("Bucket region", fields.Markup);
    }
}
