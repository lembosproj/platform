using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// A pipeline registering what it built: after every push, without knowing the platform's group ids, and more
/// than once when a job is retried.
/// </summary>
[TestClass]
public class PublishArtifactHandlerTests
{
    private const string Digest = "sha256:0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0";

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Guid ActorId, Group Owner, Component Component)> SeedAsync(string name = "checkout-api")
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context, name);

        var system = TestData.SoftwareSystem(owner.Id, actor.Id, $"{name}-system");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();

        var component = TestData.Component(owner.Id, actor.Id, system.Id, name);
        context.Components.Add(component);
        await context.SaveChangesAsync();

        return (actor.Id, owner, component);
    }

    private static PublishArtifactCommand Publish(
        Guid componentId,
        string repository = "ghcr.io/northwind/checkout-api",
        Guid? ownerId = null,
        string commit = "abc123def4567890abc123def4567890abc12345") =>
        new(componentId, repository, Digest,
            new ArtifactProvenanceDto("github.com/northwind/apps", commit, "refs/heads/main",
                "https://github.com/northwind/apps/actions/runs/42"),
            ownerId, "sha-abc123");

    private async Task<Guid> HandleAsync(Guid actorId, PublishArtifactCommand command, TestOwnershipGuard? guard = null)
    {
        await using var writing = _database.NewContext();

        var id = await new PublishArtifactCommandHandler(
                new ArtifactRepository(writing), new ComponentRepository(writing), new TestPrincipal(actorId),
                guard ?? new TestOwnershipGuard())
            .Handle(command, CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    // Why: a pipeline knows the component it built and nothing of the platform's groups. Without the default it
    // would have to be configured with a group id that silently goes stale when the component changes owner.
    [TestMethod]
    public async Task AnOmittedOwner_IsTheComponentsOwner_AndReachIsAskedOverIt()
    {
        // Given
        var (actorId, owner, component) = await SeedAsync();
        var guard = new TestOwnershipGuard();

        // When
        var id = await HandleAsync(actorId, Publish(component.Id), guard);

        // Then
        await using var reading = _database.NewContext();
        var stored = await reading.Artifacts.SingleAsync(artifact => artifact.Id == id);
        Assert.AreEqual(owner.Id, stored.OwnerId);
        Assert.AreSequenceEqual([owner.Id], [.. guard.Consulted]);
    }

    // Why: CI retries a job and re-runs a workflow. If the second publish of the same bytes were an error, every
    // re-run would be a red build for something that already succeeded — and the first record's provenance, the
    // build that actually produced the bytes, must not be overwritten by the re-run's.
    [TestMethod]
    public async Task TheSameDigestForTheSameComponent_AnswersWithTheArtifactAlreadyRegistered()
    {
        // Given
        var (actorId, _, component) = await SeedAsync();
        var first = await HandleAsync(actorId, Publish(component.Id));

        // When
        var second = await HandleAsync(
            actorId, Publish(component.Id, commit: "fedcba9876543210fedcba9876543210fedcba98"));

        // Then
        Assert.AreEqual(first, second);
        await using var reading = _database.NewContext();
        var stored = await reading.Artifacts.SingleAsync();
        Assert.AreEqual("abc123def4567890abc123def4567890abc12345", stored.Provenance.SourceCommit);
    }

    [TestMethod]
    public async Task TheSameDigestForAnotherComponent_IsRefused_NamingTheComponentThatHoldsIt()
    {
        // Given
        var (actorId, _, checkout) = await SeedAsync();
        var (_, _, billing) = await SeedAsync("billing-api");
        await HandleAsync(actorId, Publish(checkout.Id));

        // When
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => HandleAsync(actorId, Publish(billing.Id)));

        // Then
        Assert.Contains("checkout-api", refusal.Message);
    }
}
