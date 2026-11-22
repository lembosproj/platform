using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Versions;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The acts a version's status offers, the same on every versioned page (ADR017).</summary>
[TestClass]
public class VersionActsTests : PortalTestContext
{
    private const string Write = PermissionNames.InfrastructureBlueprintsWrite;
    private const string Archive = PermissionNames.InfrastructureBlueprintsArchive;

    private IRenderedComponent<VersionActs> Acts(
        VersionStatus status,
        string? blocker = null,
        bool reactivates = false,
        bool retires = true) =>
        Render<VersionActs>(parameters =>
        {
            parameters
                .Add(acts => acts.Status, status)
                .Add(acts => acts.WritePermission, Write)
                .Add(acts => acts.ArchivePermission, Archive)
                .Add(acts => acts.PublishBlocker, blocker);

            if (retires)
            {
                parameters.Add(acts => acts.OnDeprecate, () => { });
                parameters.Add(acts => acts.OnWithdraw, () => { });
            }

            if (reactivates)
                parameters.Add(acts => acts.OnReactivate, () => { });
        });

    private static IReadOnlyList<string> Labels(IRenderedComponent<VersionActs> cut) =>
        [.. cut.FindAll("button, a").Select(element => element.TextContent.Trim()).Where(text => text.Length > 0)];

    [TestMethod]
    public void ADraft_OffersRenameDiscardAndPublish()
    {
        Holding(Write, Archive);

        Assert.AreSequenceEqual(["Rename", "Discard", "Publish"], [.. Labels(Acts(VersionStatus.Draft))]);
    }

    // Why: a button sure to be refused is a button that lies. Publish is withheld while the server's readiness says
    // something stands in the way — and kept on screen, since a missing one does not say why.
    [TestMethod]
    public void ADraftSomethingStandsInTheWayOf_HasPublishWithheld()
    {
        Holding(Write, Archive);

        var publish = Acts(VersionStatus.Draft, blocker: "Outputs: 'host' says nowhere it is read from.")
            .FindAll("button").Single(button => button.TextContent.Contains("Publish", StringComparison.Ordinal));

        Assert.IsTrue(publish.HasAttribute("disabled"));
    }

    [TestMethod]
    public void APublishedVersion_OffersDeprecateAndWithdraw()
    {
        Holding(Write, Archive);

        Assert.AreSequenceEqual(["Deprecate", "Withdraw"], [.. Labels(Acts(VersionStatus.Published))]);
    }

    // Why: an API specification version has no deprecate or withdraw; offering either would be an act that cannot
    // be carried out.
    [TestMethod]
    public void APublishedVersion_OffersNothingTheAggregateHasNoCommandFor()
    {
        Holding(Write, Archive);

        Assert.IsEmpty(Labels(Acts(VersionStatus.Published, retires: false)));
    }

    // Why: a deprecated version is still in the domain's hands — it can be withdrawn, or brought back where the
    // aggregate allows it.
    [TestMethod]
    public void ADeprecatedVersion_OffersReactivateAndWithdraw()
    {
        Holding(Write, Archive);

        Assert.AreSequenceEqual(["Reactivate", "Withdraw"],
            [.. Labels(Acts(VersionStatus.Deprecated, reactivates: true))]);
    }

    // Why: bringing a withdrawn version back is an aggregate's choice; offering it where the aggregate has no such
    // command would be an act that cannot be carried out.
    [TestMethod]
    public void AWithdrawnVersion_OffersReactivate_OnlyWhereThePageCanCarryItOut()
    {
        Holding(Write, Archive);

        Assert.IsEmpty(Labels(Acts(VersionStatus.Withdrawn)));
        Assert.AreSequenceEqual(["Reactivate"], [.. Labels(Acts(VersionStatus.Withdrawn, reactivates: true))]);
    }

    [TestMethod]
    public void AReaderWithoutWrite_IsOfferedNothingOnADraft()
    {
        Holding(PermissionNames.InfrastructureBlueprintsRead);

        Assert.IsEmpty(Labels(Acts(VersionStatus.Draft)));
    }
}
