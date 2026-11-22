using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Catalog;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What a stored dependency reference makes answerable: what reads this entry, and may it be
/// archived.
/// </summary>
/// <remarks>
/// Both questions were unanswerable before. Archiving a Resource ran no dependent check at all, so
/// retiring a database three services read from succeeded quietly and the failure arrived at the
/// next deployment of each. And "what breaks if I rename this output" was answered by announcing
/// the change and hoping.
/// <para>
/// Both are the same lookup, deliberately: a query that said an entry was safe to archive while the
/// refusal disagreed would be worse than either alone.
/// </para>
/// </remarks>
[TestClass]
public class SpecReferenceIntegrityTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static readonly OutputDeclaration[] OutputsSchema = [Declare.OutputPublished("endpoint")];

    /// <summary>A component whose published spec version reads one output of a resource.</summary>
    private async Task<(EntityRef Target, Guid ComponentId)> SeedReadingSpecAsync(
        VersionStatus status = VersionStatus.Published)
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);

        var system = TestData.SoftwareSystem(owner.Id, actor.Id, "payments");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();

        var blueprint = TestData.Blueprint(
            owner.Id, actor.Id, "postgres-cluster", BlueprintType.Resource, BlueprintToolType.Terraform);
        blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, OutputsSchema, null, null, actor.Id);
        context.Blueprints.Add(blueprint);

        var resource = TestData.Resource(
            owner.Id, actor.Id, system.Id, "customers-db", blueprintId: blueprint.Id);
        context.Resources.Add(resource);

        var component = TestData.Component(
            owner.Id, actor.Id, system.Id, "checkout-api", blueprintId: blueprint.Id);
        context.Components.Add(component);
        await context.SaveChangesAsync();

        var target = EntityRef.To(CatalogEntityTypes.Resource, resource.Id);

        var spec = new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Component, component.Id), owner.Id, actor.Id);

        var version = spec.PublishNewVersion(
            "1.4.0",
            EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, Guid.CreateVersion7()),
            null, actor.Id,
            [InputValue.From("endpoint", ValueReference.ToDependency(target, "endpoint"))]);

        if (status == VersionStatus.Withdrawn)
            spec.WithdrawVersion(version.Id, "superseded", actor.Id);

        context.InstanceSpecs.Add(spec);
        await context.SaveChangesAsync();

        return (target, component.Id);
    }

    private IInstanceSpecRepository Specs() => new InstanceSpecRepository(_database.Context);

    // Why: the lookup the whole decomposed-reference decision exists for. It has to find the
    // version, name the component it belongs to, and say which output is read — "something
    // references this" is not an answer anybody can act on.
    [TestMethod]
    public async Task References_NameTheVersionTheComponentAndTheOutput()
    {
        // Given
        var (target, _) = await SeedReadingSpecAsync();

        // When
        var references = await Specs().ListInServiceReferencesToAsync(target);

        // Then
        var reference = references.Single();
        Assert.AreEqual("1.4.0", reference.VersionTag);
        Assert.Contains("checkout-api", reference.SubjectQualifiedName);
        Assert.AreSequenceEqual(["endpoint"], [.. reference.OutputKeys]);
    }

    // Why: a withdrawn version is out of service and nothing may resolve through it, so its
    // reference is a historical fact rather than a live claim on the entry. Counting it would make
    // an entry unarchivable forever on the strength of a version nobody can deploy.
    [TestMethod]
    public async Task AWithdrawnVersionsReference_DoesNotCount()
    {
        // Given
        var (target, _) = await SeedReadingSpecAsync(VersionStatus.Withdrawn);

        // When
        var references = await Specs().ListInServiceReferencesToAsync(target);

        // Then
        Assert.IsEmpty(references);
    }

    // Why: archiving a resource three services read from used to succeed quietly, and the failure
    // arrived at the next deployment of each.
    [TestMethod]
    public async Task ArchivingAReferencedEntry_IsRefusedAndNamesWhatReadsIt()
    {
        // Given
        var (target, _) = await SeedReadingSpecAsync();

        // When
        var archive = async () => await CatalogArchiveGuard.EnsureNoLiveSpecReferencesAsync(
            Specs(), target, "'customers-db'", default);

        // Then — the refusal names the version, not just the fact
        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(archive);
        Assert.Contains("cannot be archived", error.Message);
        Assert.Contains("1.4.0", error.Message);
        Assert.Contains("endpoint", error.Message);
    }

    [TestMethod]
    public async Task ArchivingAnUnreferencedEntry_IsAllowed()
    {
        // Given an entry nothing reads
        await SeedReadingSpecAsync();
        var unreferenced = EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7());

        // When / Then
        await CatalogArchiveGuard.EnsureNoLiveSpecReferencesAsync(
            Specs(), unreferenced, "'something-else'", default);
    }
}
