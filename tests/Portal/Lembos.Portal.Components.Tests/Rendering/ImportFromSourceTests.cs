using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>An import from a draft's source, waited on by following the version its reading is announced on.</summary>
[TestClass]
public sealed class ImportFromSourceTests : PortalTestContext
{
    private static readonly Guid BlueprintId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000b1");
    private static readonly Guid VersionId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000b2");

    private static IGetSourceInterfaceResult Reading(bool pending) =>
        Stub.Of<IGetSourceInterfaceResult>(new
        {
            SourceInterface = Stub.For<IGetSourceInterfaceResult>(nameof(IGetSourceInterfaceResult.SourceInterface), new
            {
                ImportPending = pending,
                ImportsInputs = true,
                LastImportSucceeded = !pending,
                LastImportMessage = pending ? null : "Imported 3 inputs."
            })
        });

    // Why: the wait was a timer that gave up after three minutes, and an import whose reading took longer stayed on
    // "Reading the source" until the page was reloaded. Followed, it settles when the reading lands, however long.
    [TestMethod]
    public void AWaitingImport_Settles_WhenItsVersionIsAnnounced()
    {
        Holding(PermissionNames.InfrastructureBlueprintsWrite);
        Answers[typeof(IGetSourceInterfaceResult)] = Reading(pending: true);
        var imported = 0;

        var button = Render<ImportFromSource>(parameters => parameters
            .Add(import => import.BlueprintId, BlueprintId)
            .Add(import => import.VersionId, VersionId)
            .Add(import => import.OnImported, () => imported++));

        button.WaitForAssertion(() => Assert.Contains("Reading the source", button.Markup));
        Assert.Contains(ActivityKey.Entity(VersionId), ActivityHub.Followed);

        Answers[typeof(IGetSourceInterfaceResult)] = Reading(pending: false);
        ActivityHub.Announce(new EntityActivity(VersionId, "blueprint-version", "changed", 2, DateTimeOffset.UtcNow));

        button.WaitForAssertion(() => Assert.AreEqual(1, imported), TimeSpan.FromSeconds(5));

        // The button renders again once the import's own callback has run, so its label is waited for too.
        button.WaitForAssertion(() => Assert.Contains("Import inputs and outputs", button.Markup), TimeSpan.FromSeconds(5));
    }
}
