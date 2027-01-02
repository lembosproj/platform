using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// Whether a spec version's input values hold up against the blueprint they are written for.
/// </summary>
/// <remarks>
/// None of these questions can be answered inside the <c>InstanceSpec</c> aggregate: the inputs
/// live on a <c>BlueprintVersion</c>, which a spec deliberately does not pin, and a cycle is a
/// property of every spec at once. So they are answered here, against a real database, where the
/// other aggregates can actually be loaded.
/// </remarks>
[TestClass]
public class InstanceSpecInputTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static InputDeclaration[] Annotated(string sizes = """{"enum":["small","medium"]}""") =>
    [
        Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer"}"""),
        Declare.SuppliedBy(InputProvider.Spec, "sizeClass", sizes),
        new("image", """{"type":"object"}""",
            Bindings: [InputBinding.Read(string.Empty, "artifact.repository")]),
        Declare.SuppliedBy(InputProvider.Spec, "endpoint", """{"type":"string"}""")
    ];

    private static readonly InputDeclaration[] AnnotatedSchema = Annotated();

    /// <summary>
    /// A blueprint that reads the environment in three places, only one of which closes the values
    /// it may take. The difference between them is the whole rule.
    /// </summary>
    private static readonly InputDeclaration[] EnvironmentReadingSchema =
    [
        new("sizeClass", """{"enum":["small","medium"]}""",
            Bindings: [InputBinding.Read(string.Empty, "environment.outputs.tier").WithProvider(InputProvider.Spec)]),
        new("hostname", """{"type":"string"}""",
            Bindings:
            [
                InputBinding.FromTemplate(string.Empty, "{{ component.name }}.{{ environment.outputs.baseDomain }}")
                    .WithProvider(InputProvider.Spec)
            ]),
        new("ingress",
            """{"type":"object","properties":{"enabled":{"type":"boolean"},"host":{"type":"string"}}}""",
            Bindings:
            [
                InputBinding.Supplied("enabled", InputProvider.Spec),
                InputBinding.Read("host", "environment.outputs.baseDomain").WithProvider(InputProvider.Spec)
            ]),
        new("team", """{"type":"string"}""",
            Bindings: [InputBinding.Read(string.Empty, "component.namespace").WithProvider(InputProvider.Spec)])
    ];

    private static readonly OutputDeclaration[] OutputsSchema =
    [
        Declare.OutputReading("endpoint", "values.endpoint"),
        Declare.OutputTemplated("secret_ref", "{{ release.name }}")
    ];

    /// <summary>The same outputs, published by a module — which reports its own and maps none.</summary>
    private static readonly OutputDeclaration[] ModuleOutputsSchema =
    [
        Declare.OutputPublished("endpoint"),
        Declare.OutputPublished("secret_ref")
    ];

    /// <summary>
    /// A component whose blueprint takes <paramref name="inputs"/>, plus a spec for it.
    /// </summary>
    private async Task<(InstanceSpec Spec, Guid ComponentId, Guid BlueprintVersionId)> SeedSpecAsync(
        IEnumerable<InputDeclaration> inputs,
        string suffix = "")
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context, suffix);

        var system = TestData.SoftwareSystem(owner.Id, actor.Id, $"checkout{suffix}");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();

        var blueprint = TestData.Blueprint(owner.Id, actor.Id, $"web-service{suffix}");
        var blueprintVersion = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, inputs, OutputsSchema, null, null, actor.Id);
        context.Blueprints.Add(blueprint);

        var component = TestData.Component(
            owner.Id, actor.Id, system.Id, $"checkout-api{suffix}", blueprintId: blueprint.Id);
        context.Components.Add(component);
        await context.SaveChangesAsync();

        // Only a *runnable* version is what an environment resolves to, so an unprobed blueprint would
        // leave nothing for the check to measure against.
        blueprint.RecordVersionAvailability(
            blueprintVersion.Id, BlueprintVersionAvailability.Available, null,
            "sha256:" + new string('a', 64), DateTimeOffset.UtcNow);

        var spec = new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Component, component.Id), owner.Id, actor.Id);
        context.InstanceSpecs.Add(spec);
        await context.SaveChangesAsync();

        return (spec, component.Id, blueprintVersion.Id);
    }

    // ── A version started from another ──

    // Why: a draft copies its seed's values as rows of its own. A value that read a dependency kept its seed's reference,
    // and the store refused one reference with two owners, so no version could be started from one that read a
    // dependency: the Portal's New version answered "Unexpected error."
    [TestMethod]
    public async Task ADraftStartedFromAVersionThatReadsADependency_IsSaved()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var builtAgainst = EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId);
        var reads = ValueReference.ToDependency(EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()), "url");
        var seed = spec.PublishNewVersion("1.0.0", builtAgainst, null, spec.CreatedById, [InputValue.From("endpoint", reads)]);
        await _database.Context.SaveChangesAsync();

        // When
        await using var writing = _database.NewContext();
        var repository = new InstanceSpecRepository(writing);
        var loaded = (await repository.GetAsync(spec.Id))!;
        var draft = loaded.StartDraftVersion("1.0.1", builtAgainst, seed.Id, null, spec.CreatedById);
        repository.Update(loaded);
        await writing.SaveChangesAsync();

        // Then
        await using var reading = _database.NewContext();
        var saved = (await new InstanceSpecRepository(reading).GetAsync(spec.Id))!;
        Assert.AreEqual("url", ((saved.Versions.Single(version => version.Id == draft.Id).InputValues.Single().Expression as ReferenceExpression)?.Reference as DependencyReference)?.Output);
        Assert.AreEqual("url", ((saved.Versions.Single(version => version.Id == seed.Id).InputValues.Single().Expression as ReferenceExpression)?.Reference as DependencyReference)?.Output);
    }

    // Why: a placement's overrides are JSON read back through the author's vocabulary, which has no word for a
    // dependency, so an override that read one was dropped on the next read — published, checked, and gone, with the
    // environment's deploys falling back to the value above without a word.
    [TestMethod]
    public async Task AnOverrideThatReadsADependency_IsReadBack()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var environment = await SeedEnvironmentAsync();
        var reads = ValueReference.ToDependency(EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()), "url");
        var intent = new PlacementIntent(
        [
            new PlacementIntentEntry(environment, [SlotDefinition.DefaultSlotName], [InputValue.From("endpoint", reads)],
                new Dictionary<string, IReadOnlyList<InputValue>>
                {
                    [SlotDefinition.DefaultSlotName] = [InputValue.From("endpoint", reads)]
                })
        ]);
        spec.PublishNewVersion("1.0.0", EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId), null,
            spec.CreatedById, intent: intent);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var saved = (await new InstanceSpecRepository(reading).GetAsync(spec.Id))!;

        // Then
        var entry = saved.Versions.Single().Intent!.Entries.Single();
        Assert.AreEqual(new ReferenceExpression(reads), entry.InputOverrides.Single().Expression);
        Assert.AreEqual(new ReferenceExpression(reads), entry.OverridesFor(SlotDefinition.DefaultSlotName).Single().Expression);
    }

    private IInstanceSpecInputValidator Validator() =>
        new InstanceSpecInputValidator(
            new ComponentRepository(_database.Context),
            new ResourceRepository(_database.Context),
            new SoftwareSystemRepository(_database.Context),
            new BlueprintRepository(_database.Context),
            new InstanceSpecRepository(_database.Context),
            new EnvironmentRepository(_database.Context),
            new EnvironmentInstanceRepository(_database.Context),
            new PlacementRuleRepository(_database.Context));

    private static InstanceSpecVersion Version(
        InstanceSpec spec,
        Guid blueprintVersionId,
        params InputValue[] values) =>
        new(spec.Id, InstanceSpecType.Component, "1.0.0",
            EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId),
            null, null, values);

    private async Task<OrchestratorDomainException> RefusalAsync(
        InstanceSpec spec,
        InstanceSpecVersion version) =>
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            async () => await CheckAsync(spec, version));

    private ValueTask CheckAsync(InstanceSpec spec, InstanceSpecVersion version) =>
        Validator().EnsurePublishableAsync(
            spec, version.VersionTag, version.BlueprintVersionRef, version.InputValues, default);

    // ── The provider split ──

    // Why: a blueprint supplying the image from the artifact means it. An author substituting a
    // literal there would deploy something other than what the release names.
    [TestMethod]
    public async Task Publish_OverAClosedDeclaredValue_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var version = Version(spec, blueprintVersionId, InputValue.Literal("image", """{"repository":"elsewhere"}"""));

        // When
        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("not open to override", error.Message);
    }

    [TestMethod]
    public async Task Publish_WithASpecSuppliedProperty_IsAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var version = Version(spec, blueprintVersionId, InputValue.Literal("replicas", "3"));

        // When / Then
        await CheckAsync(spec, version);
    }

    [TestMethod]
    public async Task Publish_NamingAPropertyTheBlueprintDoesNotHave_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var version = Version(spec, blueprintVersionId, InputValue.Literal("replicaz", "3"));

        // When
        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("is not an input", error.Message);
    }

    // Why: a spec-supplied string is the ordinary case, and the one every other test varies from.
    [TestMethod]
    public async Task Publish_AgainstASpecSuppliedString_IsAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var version = Version(spec, blueprintVersionId, InputValue.Literal("endpoint", "\"anything\""));

        // When / Then
        await CheckAsync(spec, version);
    }

    // ── The blueprint version a spec is written against ──

    // Why: the reason a spec version records one at all. Without it the only candidate is the
    // blueprint's newest runnable version, which is not necessarily what any profile pins — so a
    // value legal under the newest schema could be illegal under the pinned one, and nothing would
    // notice until a deployment.
    [TestMethod]
    public async Task Publish_IsCheckedAgainstTheVersionItWasWrittenAgainst()
    {
        // Given a component whose blueprint has a second, newer version that permits more
        var (spec, _, oldBlueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var blueprint = await new BlueprintRepository(_database.Context)
            .GetByQualifiedNameAsync(QualifiedName.Default("web-service"));

        var newer = blueprint!.PublishNewVersion(
            "2.0.0", TestData.Source(), null,
            Annotated("""{"enum":["small","medium","enormous"]}"""),
            OutputsSchema, null, null, null);
        await _database.Context.SaveChangesAsync();

        // When a value legal under 2.0.0 is written against 1.0.0
        var version = Version(spec, oldBlueprintVersionId,
            InputValue.Literal("sizeClass", "\"enormous\""));

        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("sizeClass", error.Message);

        // And the same value is fine written against the version that permits it
        await CheckAsync(spec, Version(spec, newer.Id, InputValue.Literal("sizeClass", "\"enormous\"")));
    }

    // Why: a version written against a blueprint the component is not built from was validated
    // against the wrong contract, so everything else the check says would be measuring the wrong
    // thing.
    [TestMethod]
    public async Task Publish_WrittenAgainstAnotherBlueprintsVersion_IsRefused()
    {
        // Given
        var (spec, _, _) = await SeedSpecAsync(AnnotatedSchema);
        var (_, _, elsewhere) = await SeedSpecAsync(AnnotatedSchema, "-other");

        // When
        var error = await RefusalAsync(spec, Version(spec, elsewhere));

        // Then
        Assert.Contains("not a version of", error.Message);
    }

    // Why: a draft blueprint version's content can still move, so a spec written against one was
    // checked against a contract that may no longer exist.
    [TestMethod]
    public async Task Publish_WrittenAgainstADraftBlueprintVersion_IsRefused()
    {
        // Given
        var (spec, _, _) = await SeedSpecAsync(AnnotatedSchema);
        var blueprint = (WorkloadBlueprint?)await new BlueprintRepository(_database.Context)
            .GetByQualifiedNameAsync(QualifiedName.Default("web-service"));

        var draft = blueprint!.DraftNewVersion(
            "2.0.0-rc.1", TestData.Source(), null, null, null, inputs: AnnotatedSchema, outputs: OutputsSchema);
        await _database.Context.SaveChangesAsync();

        // When
        var error = await RefusalAsync(spec, Version(spec, draft.Id));

        // Then
        Assert.Contains("draft", error.Message);
    }

    // ── Secrets ──

    // Why: a secret resolves to a reference the module mounts, an object; on a place typed as a string it would hand
    // the module a value its own type refuses, which nothing would notice until it planned.
    [TestMethod]
    public async Task Publish_WithASecretWhereTheTypeTakesNoObject_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var version = Version(spec, blueprintVersionId,
            InputValue.FromSecret("endpoint", new SecretReference("secret/checkout", "url", null)));

        // When
        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("cannot take a secret", error.Message);
    }

    // Why: the same secret on a place that takes an object is how a chart is handed one, per environment.
    [TestMethod]
    public async Task Publish_WithASecretWhereTheTypeTakesAnObject_IsAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(
            [Declare.SuppliedBy(InputProvider.Spec, "database", """{"type":"object"}""")]);
        var version = Version(spec, blueprintVersionId,
            InputValue.FromSecret("database", new SecretReference("secret/{{ environment.name }}/checkout", "password", null)));

        // When, then
        await CheckAsync(spec, version);
    }

    // ── Literal types ──

    [TestMethod]
    public async Task Publish_WithALiteralOfTheWrongType_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var version = Version(spec, blueprintVersionId, InputValue.Literal("replicas", "\"three\""));

        // When
        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("integer", error.Message);
        Assert.Contains("replicas", error.Message);
    }

    [TestMethod]
    public async Task Publish_WithALiteralOutsideAnEnum_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var version = Version(spec, blueprintVersionId, InputValue.Literal("sizeClass", "\"enormous\""));

        // When
        var error = await RefusalAsync(spec, version);

        // Then — the property from the platform's own prefix, the constraint from the validator's
        Assert.Contains("sizeClass", error.Message);
        Assert.Contains("enum", error.Message);
    }

    // ── Compatibility ──

    // Why: every spec written before its blueprint was annotated supplies nothing at all. If
    // annotating a blueprint broke those, nobody would annotate one.
    [TestMethod]
    public async Task Publish_WithNoValuesAtAll_IsUnaffected()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);

        // When / Then
        await CheckAsync(spec, Version(spec, blueprintVersionId));
    }

    // ── Dependencies ──

    [TestMethod]
    public async Task Publish_ReadingAnOutputTheTargetPublishes_IsAccepted()
    {
        // Given
        var (spec, componentId, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var target = await SeedResourceTargetAsync();
        await DeclareDependencyAsync(componentId, target);

        var version = Version(spec, blueprintVersionId, InputValue.From(
            "endpoint", ValueReference.ToDependency(target, "endpoint")));

        // When / Then
        await CheckAsync(spec, version);
    }

    // Why: the class of failure that is a misspelling. A schema is a promise about outputs and only
    // a run is the fact — but a key that was never in the contract cannot become one.
    [TestMethod]
    public async Task Publish_ReadingAnOutputTheTargetNeverPublishes_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var target = await SeedResourceTargetAsync();

        var version = Version(spec, blueprintVersionId, InputValue.From(
            "endpoint", ValueReference.ToDependency(target, "connection_strng")));

        // When
        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("never publishes", error.Message);
    }

    [TestMethod]
    public async Task Publish_ReadingFromAnEntryThatDoesNotExist_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var missing = EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7());

        var version = Version(spec, blueprintVersionId, InputValue.From(
            "endpoint", ValueReference.ToDependency(missing, "endpoint")));

        // When
        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("not an entry this platform knows", error.Message);
    }

    // ── Cycles ──

    // Why: refused at publish, over spec versions rather than components. The path is named,
    // because "there is a cycle" without it is a puzzle rather than a message.
    [TestMethod]
    public async Task Publish_ClosingADependencyCycle_IsRefusedAndNamesThePath()
    {
        // Given two components, the second already reading the first
        var (first, firstComponentId, firstBlueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var (second, secondComponentId, secondBlueprintVersionId) = await SeedSpecAsync(AnnotatedSchema, "-two");

        second.PublishNewVersion(
            "1.0.0",
            EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, secondBlueprintVersionId),
            null, null,
            [InputValue.From("endpoint", ValueReference.ToDependency(
                EntityRef.To(CatalogEntityTypes.Component, firstComponentId), "endpoint"))]);
        _database.Context.InstanceSpecs.Update(second);
        await _database.Context.SaveChangesAsync();

        // When the first tries to read the second back
        var closing = Version(first, firstBlueprintVersionId, InputValue.From(
            "endpoint", ValueReference.ToDependency(
                EntityRef.To(CatalogEntityTypes.Component, secondComponentId), "endpoint")));

        var error = await RefusalAsync(first, closing);

        // Then
        Assert.Contains("cycle", error.Message);
        Assert.Contains("→", error.Message);
    }

    // Why: a release waits for what it reads to be built (ADR015), so two resources reading each other would each wait
    // for the other forever. Refused at publish, as a loop between components is.
    [TestMethod]
    public async Task Publish_ClosingADependencyCycleBetweenResources_IsRefusedAndNamesThePath()
    {
        // Given two resources, the second already reading the first
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context, "-cycle");
        var system = TestData.SoftwareSystem(owner.Id, actor.Id, "orders");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();

        var first = TestData.Resource(owner.Id, actor.Id, system.Id, "orders-db");
        var second = TestData.Resource(owner.Id, actor.Id, system.Id, "orders-cache");
        context.Resources.AddRange(first, second);
        var firstSpec = new InstanceSpec(InstanceSpecType.Resource, first.ToRef(), owner.Id, actor.Id);
        var secondSpec = new InstanceSpec(InstanceSpecType.Resource, second.ToRef(), owner.Id, actor.Id);
        context.InstanceSpecs.AddRange(firstSpec, secondSpec);
        await context.SaveChangesAsync();

        var blueprintVersionRef = EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, Guid.CreateVersion7());
        secondSpec.PublishNewVersion(
            "1.0.0", blueprintVersionRef, null, null, [InputValue.From("db", ValueReference.ToDependency(first.ToRef(), "url"))]);
        await context.SaveChangesAsync();

        // When the first tries to read the second back
        var problems = await Validator().ProblemsAsync(
            firstSpec, blueprintVersionRef, [InputValue.From("cache", ValueReference.ToDependency(second.ToRef(), "url"))], default);

        // Then
        Assert.IsTrue(
            problems.Any(problem => problem.Note.Contains($"cycle: {first.Name} → {second.Name} → {first.Name}", StringComparison.Ordinal)),
            string.Join(" | ", problems.Select(problem => problem.Note)));
    }

    // Why: a chain is not a loop, and refusing one would refuse service discovery — the most
    // common real dependency there is.
    [TestMethod]
    public async Task Publish_ReadingAComponentThatReadsNothingBack_IsAccepted()
    {
        // Given
        var (first, firstComponentId, firstBlueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var (_, secondComponentId, _) = await SeedSpecAsync(AnnotatedSchema, "-two");
        await DeclareDependencyAsync(
            firstComponentId, EntityRef.To(CatalogEntityTypes.Component, secondComponentId));

        var version = Version(first, firstBlueprintVersionId, InputValue.From(
            "endpoint", ValueReference.ToDependency(
                EntityRef.To(CatalogEntityTypes.Component, secondComponentId), "endpoint")));

        // When / Then
        await CheckAsync(first, version);
    }

    /// <summary>
    /// Declares the catalogue edge a dependency reference presupposes.
    /// </summary>
    /// <remarks>
    /// Every accepted-path test below needs this, which is the rule stating itself: a spec reading
    /// an entry the catalogue has never heard of is an edge the relations map cannot draw.
    /// </remarks>
    private async Task DeclareDependencyAsync(Guid componentId, EntityRef target)
    {
        var component = await new ComponentRepository(_database.Context).GetAsync(componentId);
        var actorId = component!.CreatedById!.Value;

        component.ReplaceDependencies(
            [.. component.Dependencies, new CatalogDependency(CatalogDependencyType.DependsOn, target)],
            actorId);

        await _database.Context.SaveChangesAsync();
    }

    private async Task<EntityRef> SeedResourceTargetAsync()
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context, "-target");

        var system = TestData.SoftwareSystem(owner.Id, actor.Id, "payments");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();

        var blueprint = TestData.Blueprint(
            owner.Id, actor.Id, "postgres-cluster", BlueprintType.Resource,
            BlueprintToolType.Terraform);
        var version = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, ModuleOutputsSchema, null, null, actor.Id);
        context.Blueprints.Add(blueprint);

        var resource = TestData.Resource(
            owner.Id, actor.Id, system.Id, "customers-db", blueprintId: blueprint.Id);
        context.Resources.Add(resource);
        await context.SaveChangesAsync();

        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null,
            "sha256:" + new string('b', 64), DateTimeOffset.UtcNow);
        await context.SaveChangesAsync();

        return EntityRef.To(CatalogEntityTypes.Resource, resource.Id);
    }

    // ── An override must still hold in every environment ──

    // Why: the one place a spec version can stop being environment-agnostic without anything
    // looking wrong. The blueprint reads the host per environment; a literal written over it holds
    // in the environment its author had in mind and is wrong in the rest — and it is a perfectly
    // valid string, so nothing else here would catch it.
    [TestMethod]
    public async Task Publish_WithALiteralOverAnEnvironmentReadingDefault_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(EnvironmentReadingSchema, "-env");
        var version = Version(spec, blueprintVersionId,
            InputValue.Literal("hostname", "\"payments.prod.example.com\""));

        // When
        var error = await RefusalAsync(spec, version);

        // Then — and it says what fills the value instead, because a refusal an author cannot act
        // on is worse than none
        Assert.Contains("differs per environment", error.Message);
        Assert.Contains("environment.outputs.baseDomain", error.Message);
    }

    // Why: the escape, and the reason this is a rule about vocabulary rather than about overriding.
    // `small` is an abstract class the platform reinterprets per environment, so a spec saying
    // `small` stays true in preview and in production alike.
    [TestMethod]
    public async Task Publish_WithALiteralFromAClosedVocabulary_IsAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(EnvironmentReadingSchema, "-enum");
        var version = Version(spec, blueprintVersionId,
            InputValue.Literal("sizeClass", "\"medium\""));

        // When / Then
        await CheckAsync(spec, version);
    }

    // Why: the rule is about fixing a value, not about disagreeing with the blueprint. A template
    // resolves per environment exactly as the default it replaced did, so the author who genuinely
    // needs a different host is not blocked.
    [TestMethod]
    public async Task Publish_WithATemplateOverAnEnvironmentReadingDefault_IsAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(EnvironmentReadingSchema, "-tmpl");
        var version = Version(spec, blueprintVersionId,
            InputValue.FromTemplate("hostname", "{{ component.name }}.internal.{{ environment.outputs.baseDomain }}"));

        // When / Then
        await CheckAsync(spec, version);
    }

    // Why: it binds member by member. `ingress` reads the environment at `host` and not at
    // `enabled`, and refusing the whole block would let one string's provenance decide the fate of
    // every field beside it.
    [TestMethod]
    public async Task Publish_WithALiteralBesideAnEnvironmentReadingMember_IsAccepted()
    {
        // Given a literal that fills `enabled` and leaves `host` to the blueprint
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(EnvironmentReadingSchema, "-member");
        var version = Version(spec, blueprintVersionId,
            InputValue.Literal("ingress", """{"enabled":true}"""));

        // When / Then
        await CheckAsync(spec, version);
    }

    // Why: the other half of the same rule. Filling the member that *is* read per environment is
    // refused, whether it arrives as a whole object or as a path.
    [TestMethod]
    public async Task Publish_WithALiteralAtAnEnvironmentReadingMember_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(EnvironmentReadingSchema, "-member-set");
        var version = Version(spec, blueprintVersionId,
            InputValue.Literal("ingress", """{"enabled":true,"host":"payments.prod.example.com"}"""));

        // When
        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("ingress.host", error.Message);
    }

    // Why: "differs per environment" is a property of the reference, not a list of parameters. A
    // component's namespace travels with the declaration, so a literal over it pins nothing.
    [TestMethod]
    public async Task Publish_WithALiteralOverADefaultThatDoesNotVary_IsAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(EnvironmentReadingSchema, "-invariant");
        var version = Version(spec, blueprintVersionId, InputValue.Literal("team", "\"payments\""));

        // When / Then
        await CheckAsync(spec, version);
    }

    // ── A dependency reference presupposes a catalogue edge ──

    // Why: the catalogue and the delivery model were writing the same edge from two directions and
    // neither consulted the other, so a spec could read a resource the catalogue had never heard of
    // — and the relations map, which is what people look at to answer "what does this talk to",
    // would not draw it.
    [TestMethod]
    public async Task Publish_ReadingAnEntryTheComponentDoesNotDependOn_IsRefused()
    {
        // Given a target that exists and publishes the output, but no declared dependency on it
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema, "-undeclared");
        var target = await SeedResourceTargetAsync();

        var version = Version(spec, blueprintVersionId, InputValue.From(
            "endpoint", ValueReference.ToDependency(target, "endpoint")));

        // When
        var error = await RefusalAsync(spec, version);

        // Then — and it says where to go and do something about it
        Assert.Contains("does not declare a dependency", error.Message);
        Assert.Contains("Dependencies tab", error.Message);
    }

    // ── What the spec must answer ──

    /// <summary>A blueprint requiring one input of the spec, with no default of its own.</summary>
    private static readonly InputDeclaration[] RequiringSchema =
    [
        Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer"}"""),
        Declare.SuppliedBy(InputProvider.Spec, "port", """{"type":"integer"}""", required: true)
    ];

    // Why: a spec version is the only place its blueprint's spec inputs are answered, so publishing one that
    // leaves a required input empty only moved the failure to the plan of whoever deployed next.
    [TestMethod]
    public async Task Publish_LeavingARequiredInputUnanswered_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(RequiringSchema);
        var version = Version(spec, blueprintVersionId, InputValue.Literal("replicas", "2"));

        // When
        var error = await RefusalAsync(spec, version);

        // Then
        Assert.Contains("'port' is required", error.Message);
    }

    // Why: a value every environment supplies for itself answers the input as surely as one written once, and
    // refusing it would force an author to invent a base value nothing uses.
    [TestMethod]
    public async Task Publish_ARequiredInputEveryEnvironmentOverrides_IsAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(RequiringSchema);
        var environment = await SeedEnvironmentAsync();
        var intent = new PlacementIntent(
            [new PlacementIntentEntry(environment, [SlotDefinition.DefaultSlotName], [InputValue.Literal("port", "8080")])]);

        // When
        await Validator().EnsurePublishableAsync(
            spec, "1.0.0", EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId), [],
            default, intent);

        // Then: no refusal.
    }

    // Why: the same for the slot layer — a value every slot of an environment supplies for itself answers the input
    // there, and one slot left without it is a gap that fails in front of whoever deploys to it.
    [TestMethod]
    public async Task Publish_ARequiredInputEverySlotOverrides_IsAccepted_AndOneSlotWithout_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(RequiringSchema);
        var environment = await SeedEnvironmentAsync();
        var builtAgainst = EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId);
        IReadOnlyList<InputValue> port = [InputValue.Literal("port", "8080")];

        var everySlot = new PlacementIntent([new PlacementIntentEntry(environment, ["eu-west", "eu-north"], null,
            new Dictionary<string, IReadOnlyList<InputValue>> { ["eu-west"] = port, ["eu-north"] = port })]);
        var oneSlot = new PlacementIntent([new PlacementIntentEntry(environment, ["eu-west", "eu-north"], null,
            new Dictionary<string, IReadOnlyList<InputValue>> { ["eu-west"] = port })]);

        // When
        var everySlotProblems = await Validator().ProblemsAsync(spec, builtAgainst, [], default, everySlot);
        var oneSlotProblems = await Validator().ProblemsAsync(spec, builtAgainst, [], default, oneSlot);

        // Then
        Assert.DoesNotContain(problem => problem.Note.Contains("'port' is required"), everySlotProblems);
        Assert.Contains(problem => problem.Note.Contains("'port' is required"), oneSlotProblems);
    }

    // Why: the refusal a release gives for a draining slot is said on the draft first, in the same words, so the
    // author learns it before publishing rather than from a release that would not cut.
    [TestMethod]
    public async Task Publish_IntoADrainingSlot_IsBlocked_UnderPlacement()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var context = _database.Context;
        var environment = new DeliveryEnvironment(
            QualifiedName.Default("prod"), EnvironmentType.Dedicated, EnvironmentStage.Production,
            context.Groups.First().Id, null, null);
        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())), null, false,
            [new SlotDefinition("eu-west", null), new SlotDefinition("eu-north", null)],
            null, null, null, null);
        context.Environments.Add(environment);
        var euWest = new SlotInstance(
            environment.ToRef(), "eu-west",
            EnvironmentDesiredState.For(environment.EffectiveVersion!, environment.EffectiveVersion!.FindSlot("eu-west")!),
            environment.OwnerId, null);
        euWest.Drain(until: null, reason: null, null);
        context.SlotInstances.Add(euWest);
        await context.SaveChangesAsync();

        var builtAgainst = EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId);
        var intent = new PlacementIntent([new PlacementIntentEntry(environment.ToRef(), ["eu-west", "eu-north"])]);

        // When
        var problems = await Validator().ProblemsAsync(spec, builtAgainst, [], default, intent);

        // Then
        var problem = problems.Single(candidate => candidate.Note.Contains("draining"));
        Assert.AreEqual(InstanceSpecSections.DestinationsAndReleasePath, problem.Section);
        Assert.AreEqual(ReadinessStatus.Blocked, problem.Status);
        Assert.Contains("'eu-west'", problem.Note);
        Assert.Contains("Remove it from this version", problem.Note);
    }

    // Why: the check loaded the subject as a component only, so a resource spec's values were never compared with
    // its blueprint — a misspelt or closed input reached the run.
    [TestMethod]
    public async Task Publish_AResourceSpec_IsCheckedAgainstItsBlueprint()
    {
        // Given
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id, "accounts");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();

        var blueprint = TestData.Blueprint(owner.Id, actor.Id, "postgres", BlueprintType.Resource, BlueprintToolType.Terraform);
        var blueprintVersion = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, [Declare.SuppliedBy(InputProvider.Spec, "storageGb", """{"type":"integer"}""")],
            null, null, null, actor.Id);
        context.Blueprints.Add(blueprint);

        var resource = TestData.Resource(owner.Id, actor.Id, system.Id, "customers-db", blueprint.Id);
        context.Resources.Add(resource);

        var spec = new InstanceSpec(
            InstanceSpecType.Resource, EntityRef.To(CatalogEntityTypes.Resource, resource.Id), owner.Id, actor.Id);
        context.InstanceSpecs.Add(spec);
        await context.SaveChangesAsync();

        // When
        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(async () =>
            await Validator().EnsurePublishableAsync(
                spec, "1.0.0", EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersion.Id),
                [InputValue.Literal("storageGB", "20")], default));

        // Then
        Assert.Contains("'storageGB' is not an input", error.Message);
    }

    // Why: publishing a stored draft checked its base values and not the overrides each environment carries, so a
    // value refused when the version was published in one step was accepted when it was saved first.
    [TestMethod]
    public async Task PublishingADraft_ChecksItsPerEnvironmentOverrides()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var environment = await SeedEnvironmentAsync();
        var draft = spec.DraftNewVersion(
            "1.0.0", EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId), null, null,
            intent: new PlacementIntent(
            [
                new PlacementIntentEntry(environment, [SlotDefinition.DefaultSlotName],
                    [InputValue.Literal("replicas", "\"three\"")])
            ]));
        await _database.Context.SaveChangesAsync();

        // When
        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(async () =>
            await new PublishInstanceSpecDraftCommandHandler(
                    new InstanceSpecRepository(_database.Context), new TestPrincipal(null), new TestOwnershipGuard(), Validator())
                .Handle(new PublishInstanceSpecDraftCommand(spec.Id, draft.Id), default));

        // Then
        Assert.Contains("override for", error.Message);
        Assert.Contains("'replicas'", error.Message);
    }

    // ── The release path ──

    // Why: approval gates and "verified below" are gone from the path (ADR015). What "verified below" guarded — a
    // build going to production before anything below had run it — is now a rule about the path's shape, refused
    // when the version is published rather than when a release is already on its way.
    [TestMethod]
    public async Task Publish_APathEnteringProductionStraightAfterRelease_WhileItDeploysBelow_IsRefused()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var prod = await SeedEnvironmentAsync();
        var staging = await SeedEnvironmentAsync("staging", EnvironmentStage.Staging);
        var intent = new PlacementIntent(
        [
            new PlacementIntentEntry(staging, [SlotDefinition.DefaultSlotName]),
            new PlacementIntentEntry(prod, [SlotDefinition.DefaultSlotName])
        ]);
        var alongside = new ReleaseGraph(
            [new ReleaseNode("staging", staging), new ReleaseNode("prod", prod)],
            [new ReleaseEdge(null, "staging"), new ReleaseEdge(null, "prod")]);

        // When
        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(async () =>
            await Validator().EnsurePublishableAsync(
                spec, "1.0.0", EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId), [],
                default, intent, alongside));

        // Then
        Assert.Contains("'prod' enters production straight after release", error.Message);
    }

    // Why: a path that only deploys to production has nothing below to go through; refusing it would make a
    // production-only platform unable to publish a path at all.
    [TestMethod]
    public async Task Publish_APathThatOnlyDeploysToProduction_IsAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var prod = await SeedEnvironmentAsync();
        var intent = new PlacementIntent([new PlacementIntentEntry(prod, [SlotDefinition.DefaultSlotName])]);
        var onlyProduction = new ReleaseGraph([new ReleaseNode("prod", prod)], [new ReleaseEdge(null, "prod")]);

        // When
        await Validator().EnsurePublishableAsync(
            spec, "1.0.0", EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId), [],
            default, intent, onlyProduction);

        // Then: no refusal.
    }

    /// <summary>A published environment offering its one undivided slot, for an intent to name.</summary>
    // ── A draft, section by section (ADR017) ──

    private async Task<Guid> SendAsync<TCommand>(
        TCommand command,
        Func<InstanceSpecRepository, Func<TCommand, CancellationToken, ValueTask<Guid>>> handler)
    {
        await using var writing = _database.NewContext();
        var id = await handler(new InstanceSpecRepository(writing))(command, CancellationToken.None);
        await writing.SaveChangesAsync();
        return id;
    }

    private Task<Guid> StartAsync(Guid specId, Guid blueprintVersionId, Guid? copyFrom = null, string tag = "1.0.0") =>
        SendAsync(new StartInstanceSpecDraftCommand(specId, tag, blueprintVersionId, copyFrom),
            specs => new StartInstanceSpecDraftCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

    private Task<Guid> SetInputsAsync(Guid specId, Guid versionId, params InputValueInput[] values) =>
        SendAsync(new SetInstanceSpecDraftInputsCommand(specId, versionId, values),
            specs => new SetInstanceSpecDraftInputsCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

    private async Task<IReadOnlyList<ReadinessSectionDto>> ReadinessAsync(Guid specId, Guid versionId)
    {
        await using var reading = _database.NewContext();
        return (await new GetInstanceSpecVersionReadinessQueryHandler(
                new InstanceSpecRepository(reading), Validator(), new WorkloadInstanceRepository(reading),
                new EnvironmentRepository(reading), new EnvironmentInstanceRepository(reading), new ComponentRepository(reading),
                new StateFileRepository(reading))
            .Handle(new GetInstanceSpecVersionReadinessQuery(specId, versionId), CancellationToken.None))!;
    }

    private async Task PublishAsync(Guid specId, Guid versionId)
    {
        await using var writing = _database.NewContext();
        await new PublishInstanceSpecDraftCommandHandler(
                new InstanceSpecRepository(writing), new TestPrincipal(null), new TestOwnershipGuard(), Validator())
            .Handle(new PublishInstanceSpecDraftCommand(specId, versionId), CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private static ReadinessSectionDto Section(IReadOnlyList<ReadinessSectionDto> readiness, string section) =>
        readiness.Single(item => item.Section == section);

    // Why: each section is its own load, change and save; a value lost on the way, or a problem filed under the wrong
    // section, sends an author to the wrong card.
    [TestMethod]
    public async Task ADraftSavedBySection_IsReadBack_AndItsReadinessNamesTheBadValueUnderInputs()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var draftId = await StartAsync(spec.Id, blueprintVersionId);

        // When
        await SetInputsAsync(spec.Id, draftId, new InputValueInput("replicas", new ValueExpressionInput(Literal: "\"three\"")));
        var readiness = await ReadinessAsync(spec.Id, draftId);

        // Then
        Assert.AreEqual(ReadinessStatus.Ready, Section(readiness, InstanceSpecSections.BuiltAgainst).Status);
        Assert.AreEqual(ReadinessStatus.Caution, Section(readiness, InstanceSpecSections.DestinationsAndReleasePath).Status);
        var inputs = Section(readiness, InstanceSpecSections.Inputs);
        Assert.AreEqual(ReadinessStatus.Blocked, inputs.Status);
        Assert.Contains("'replicas'", inputs.Note);
    }

    // Why: the readiness a page shows and the refusal a publish gives must be one reading — a band that says ready
    // over a publish that refuses, or the reverse, is the screen lying (ADR017).
    [TestMethod]
    public async Task PublishRefusesExactlyWhenReadinessWithholds()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var bad = await StartAsync(spec.Id, blueprintVersionId, tag: "1.0.0");
        await SetInputsAsync(spec.Id, bad, new InputValueInput("replicaz", new ValueExpressionInput(Literal: "3")));
        var good = await StartAsync(spec.Id, blueprintVersionId, tag: "1.1.0");
        await SetInputsAsync(spec.Id, good, new InputValueInput("replicas", new ValueExpressionInput(Literal: "3")));

        foreach (var draftId in new[] { bad, good })
        {
            // When
            var withholds = (await ReadinessAsync(spec.Id, draftId))
                .Any(section => section.Status is ReadinessStatus.Blocked or ReadinessStatus.Pending);
            Exception? refusal = null;
            try
            {
                await PublishAsync(spec.Id, draftId);
            }
            catch (OrchestratorDomainException error)
            {
                refusal = error;
            }

            // Then
            Assert.AreEqual(withholds, refusal is not null, $"draft {draftId}: {refusal?.Message}");
        }
    }

    // Why: moving a draft to a newer blueprint version keeps what was written, so switching back loses nothing — and a
    // value the new version no longer takes is named where it can be fixed rather than dropped in silence.
    [TestMethod]
    public async Task ChangingBuiltAgainst_KeepsTheValues_AndInputsNamesTheOneNoLongerAccepted()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var blueprint = _database.Context.Blueprints.Single();
        var newer = blueprint.PublishNewVersion(
            "2.0.0", TestData.Source(), null, [Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer"}""")],
            OutputsSchema, null, null, null);
        await _database.Context.SaveChangesAsync();
        var draftId = await StartAsync(spec.Id, blueprintVersionId);
        await SetInputsAsync(spec.Id, draftId, new InputValueInput("endpoint", new ValueExpressionInput(Literal: "\"https://x\"")));

        // When
        await SendAsync(new SetInstanceSpecDraftBlueprintCommand(spec.Id, draftId, newer.Id),
            specs => new SetInstanceSpecDraftBlueprintCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

        // Then
        await using var reading = _database.NewContext();
        var draft = (await new InstanceSpecRepository(reading).GetAsync(spec.Id))!.FindVersion(draftId)!;
        Assert.AreEqual(newer.Id, draft.BlueprintVersionRef.Id);
        Assert.IsNotNull(draft.FindValue("endpoint"));
        var inputs = Section(await ReadinessAsync(spec.Id, draftId), InstanceSpecSections.Inputs);
        Assert.AreEqual(ReadinessStatus.Blocked, inputs.Status);
        Assert.Contains("'endpoint'", inputs.Note);
    }

    // Why: a layer an author adds is saved where they put it, saying nothing yet — one kept only on the page was gone
    // on the next reload, and the author added it again before every value.
    [TestMethod]
    public async Task AnAddedLayer_SayingNothing_IsSaved()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var environment = await SeedEnvironmentAsync();
        var draftId = await StartAsync(spec.Id, blueprintVersionId);
        await SendAsync(new SetInstanceSpecDraftDeliveryCommand(spec.Id, draftId,
                [new SpecPlacementInput(environment.Id, [SlotDefinition.DefaultSlotName])]),
            specs => new SetInstanceSpecDraftDeliveryCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

        // When
        await SendAsync(new SetInstanceSpecDraftInputsCommand(spec.Id, draftId, [],
                [new EnvironmentInputOverridesInput(environment.Id, [])],
                [new SlotInputOverridesInput(environment.Id, SlotDefinition.DefaultSlotName, [])]),
            specs => new SetInstanceSpecDraftInputsCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

        // Then
        await using var reading = _database.NewContext();
        var entry = (await new InstanceSpecRepository(reading).GetAsync(spec.Id))!.FindVersion(draftId)!.Intent!.Entries.Single();
        Assert.IsTrue(entry.HasEnvironmentLayer);
        Assert.IsTrue(entry.SlotOverrides.ContainsKey(SlotDefinition.DefaultSlotName));
    }

    // Why: a merge is worked out on the values as written, so a list merged into nothing above would silently become
    // the layer's own list — the readiness says so instead, and is satisfied once Common writes the list.
    [TestMethod]
    public async Task AListMergedIntoNothingAbove_IsNamed_AndMergingIntoCommonsList_IsReady()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(
        [
            Declare.SuppliedBy(InputProvider.Spec, "ports",
                """{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"port":{"type":"integer"}}}}""")
        ]);
        var environment = await SeedEnvironmentAsync();
        var draftId = await StartAsync(spec.Id, blueprintVersionId);
        await SendAsync(new SetInstanceSpecDraftDeliveryCommand(spec.Id, draftId,
                [new SpecPlacementInput(environment.Id, [SlotDefinition.DefaultSlotName])]),
            specs => new SetInstanceSpecDraftDeliveryCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

        var layer = new EnvironmentInputOverridesInput(environment.Id,
            [new InputValueInput("ports", new ValueExpressionInput(Literal: """[{"name":"admin","port":9443}]"""))],
            [new InputMergeRuleInput("ports", "Merge", "name")]);

        Task Inputs(IReadOnlyList<InputValueInput> common) =>
            SendAsync(new SetInstanceSpecDraftInputsCommand(spec.Id, draftId, common, [layer]),
                specs => new SetInstanceSpecDraftInputsCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

        // When
        await Inputs([]);
        var nothingAbove = Section(await ReadinessAsync(spec.Id, draftId), InstanceSpecSections.Inputs);
        await Inputs([new InputValueInput("ports", new ValueExpressionInput(Literal: """[{"name":"http","port":8080}]"""))]);
        var commonsList = Section(await ReadinessAsync(spec.Id, draftId), InstanceSpecSections.Inputs);

        // Then
        Assert.AreEqual(ReadinessStatus.Blocked, nothingAbove.Status);
        Assert.Contains("nothing above", nothingAbove.Note);
        Assert.AreEqual(ReadinessStatus.Ready, commonsList.Status, commonsList.Note);

        await using var reading = _database.NewContext();
        var draft = (await new InstanceSpecRepository(reading).GetAsync(spec.Id))!.FindVersion(draftId)!;
        Assert.AreEqual(
            new LiteralExpression("""[{"name":"http","port":8080},{"name":"admin","port":9443}]"""),
            draft.ValuesFor(EntityRef.To(DeliveryEntityTypes.Environment, environment.Id)).Single(value => value.Name == "ports").Expression);
    }

    // Why: an item's member answered on its own — its name from a template — is part of the item's shape, and an item
    // whose key is not written as a value is appended; refusing either made a templated port impossible to add.
    [TestMethod]
    public async Task AMergedItemWithATemplatedKey_IsAppended_AndItsShapeIsChecked()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(
        [
            Declare.SuppliedBy(InputProvider.Spec, "ports",
                """{"type":"array","items":{"type":"object","required":["name"],"properties":{"name":{"type":"string"},"port":{"type":"integer"}}}}""")
        ]);
        var environment = await SeedEnvironmentAsync();
        var draftId = await StartAsync(spec.Id, blueprintVersionId);
        await SendAsync(new SetInstanceSpecDraftDeliveryCommand(spec.Id, draftId,
                [new SpecPlacementInput(environment.Id, [SlotDefinition.DefaultSlotName])]),
            specs => new SetInstanceSpecDraftDeliveryCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

        // When
        await SendAsync(new SetInstanceSpecDraftInputsCommand(spec.Id, draftId,
                [new InputValueInput("ports", new ValueExpressionInput(Literal: """[{"name":"http","port":8080}]"""))],
                [
                    new EnvironmentInputOverridesInput(environment.Id,
                        [
                            new InputValueInput("ports", new ValueExpressionInput(Literal: """[{"port":8000}]""")),
                            new InputValueInput("ports[0].name", new ValueExpressionInput(Template: "{{ component.name }}"))
                        ],
                        [new InputMergeRuleInput("ports", "Merge", "name")])
                ]),
            specs => new SetInstanceSpecDraftInputsCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);
        var inputs = Section(await ReadinessAsync(spec.Id, draftId), InstanceSpecSections.Inputs);

        // Then
        Assert.AreEqual(ReadinessStatus.Ready, inputs.Status, inputs.Note);
    }

    // Why: a layer is stored as what differs from what it reads — whoever writes it, the Portal or a CLI — so a value it
    // only repeats goes on following the layer above instead of pinning today's answer.
    [TestMethod]
    public async Task ALayerSaved_KeepsOnlyWhatDiffersFromCommon()
    {
        // Given
        var (spec, _, blueprintVersionId) = await SeedSpecAsync(AnnotatedSchema);
        var environment = await SeedEnvironmentAsync();
        var draftId = await StartAsync(spec.Id, blueprintVersionId);
        await SendAsync(new SetInstanceSpecDraftDeliveryCommand(spec.Id, draftId,
                [new SpecPlacementInput(environment.Id, [SlotDefinition.DefaultSlotName])]),
            specs => new SetInstanceSpecDraftDeliveryCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

        // When
        await SendAsync(new SetInstanceSpecDraftInputsCommand(spec.Id, draftId,
                [new InputValueInput("replicas", new ValueExpressionInput(Literal: "3"))],
                [new EnvironmentInputOverridesInput(environment.Id, [new InputValueInput("replicas", new ValueExpressionInput(Literal: "3"))])]),
            specs => new SetInstanceSpecDraftInputsCommandHandler(specs, new TestPrincipal(null), new TestOwnershipGuard()).Handle);

        // Then
        await using var reading = _database.NewContext();
        var entry = (await new InstanceSpecRepository(reading).GetAsync(spec.Id))!.FindVersion(draftId)!.Intent!.Entries.Single();
        Assert.IsEmpty(entry.InputOverrides);
        Assert.IsTrue(entry.HasEnvironmentLayer, "the layer stays, saying nothing");
    }

    // Why: retention is stored as the version's own columns, and a draft copied from a version holding one shared its
    // instance — two owners of one row, refused on save as an unexpected error. Only a save shows it.
    [TestMethod]
    public async Task ADraftCopiedFromAResourceVersionWithRetention_IsSaved()
    {
        // Given
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id, "accounts");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();
        var blueprint = TestData.Blueprint(owner.Id, actor.Id, "postgres", BlueprintType.Resource, BlueprintToolType.Terraform);
        var blueprintVersion = blueprint.PublishNewVersion("1.0.0", TestData.Source(), null, [], null, null, null, actor.Id);
        context.Blueprints.Add(blueprint);
        var resource = TestData.Resource(owner.Id, actor.Id, system.Id, "customers-db", blueprint.Id);
        context.Resources.Add(resource);
        var spec = new InstanceSpec(
            InstanceSpecType.Resource, EntityRef.To(CatalogEntityTypes.Resource, resource.Id), owner.Id, actor.Id);
        var published = spec.PublishNewVersion(
            "1.0.0", EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersion.Id), null, actor.Id,
            retention: new RetentionPolicy(false, TimeSpan.FromDays(7), true));
        context.InstanceSpecs.Add(spec);
        await context.SaveChangesAsync();

        // When
        var draftId = await StartAsync(spec.Id, blueprintVersion.Id, published.Id, "1.1.0");

        // Then
        await using var reading = _database.NewContext();
        var draft = (await new InstanceSpecRepository(reading).GetAsync(spec.Id))!.FindVersion(draftId)!;
        Assert.AreEqual(TimeSpan.FromDays(7), draft.Retention!.OrphanGrace);
        Assert.IsTrue(draft.Retention.SnapshotBeforeDecommission);
    }

    // Why: a placement under a retention asking for a snapshot its blueprint cannot take is refused its teardown, and a
    // drain waiting on it never ends. Readiness shows it under Retention and publishing refuses it, as the teardown
    // would, rather than letting the version through.
    [TestMethod]
    public async Task ARetentionAskingForASnapshotTheBlueprintCannotTake_IsNotPublishable()
    {
        // Given: a blueprint version with no input that reads retention.snapshotBeforeDestroy, and a draft asking for one.
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id, "accounts");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();
        var blueprint = TestData.Blueprint(owner.Id, actor.Id, "postgres", BlueprintType.Resource, BlueprintToolType.Terraform);
        var blueprintVersion = blueprint.PublishNewVersion("1.0.0", TestData.Source(), null, [], null, null, null, actor.Id);
        context.Blueprints.Add(blueprint);
        var resource = TestData.Resource(owner.Id, actor.Id, system.Id, "customers-db", blueprint.Id);
        context.Resources.Add(resource);
        var spec = new InstanceSpec(
            InstanceSpecType.Resource, EntityRef.To(CatalogEntityTypes.Resource, resource.Id), owner.Id, actor.Id);
        var published = spec.PublishNewVersion(
            "1.0.0", EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, blueprintVersion.Id), null, actor.Id,
            retention: new RetentionPolicy(false, TimeSpan.FromMinutes(10), true));
        context.InstanceSpecs.Add(spec);
        await context.SaveChangesAsync();
        var draftId = await StartAsync(spec.Id, blueprintVersion.Id, published.Id, "1.1.0");

        // When
        var retention = Section(await ReadinessAsync(spec.Id, draftId), InstanceSpecSections.Retention);
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => PublishAsync(spec.Id, draftId));

        // Then
        Assert.AreEqual(ReadinessStatus.Blocked, retention.Status);
        Assert.Contains("retention.snapshotBeforeDestroy", retention.Note);
        Assert.Contains("retention.snapshotBeforeDestroy", refused.Message);
    }

    private async Task<EntityRef> SeedEnvironmentAsync(string name = "prod", EnvironmentStage? stage = null)
    {
        var context = _database.Context;
        var owner = context.Groups.First();

        var environment = new DeliveryEnvironment(
            QualifiedName.Default(name), EnvironmentType.Dedicated, stage ?? EnvironmentStage.Production, owner.Id, null, null);
        // An account and a cluster, so a module or a chart placed here has what its level runs under.
        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            [
                Hosting.Entry(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())),
                Hosting.Entry(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7()), ExecutionTargetType.KubernetesCluster)
            ],
            null, false, null, null, null, null, null);

        context.Environments.Add(environment);
        await context.SaveChangesAsync();

        return environment.ToRef();
    }
}
