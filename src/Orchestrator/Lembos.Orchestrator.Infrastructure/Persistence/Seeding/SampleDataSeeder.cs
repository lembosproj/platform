using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>
/// Writes <see cref="Northwind"/> into an empty installation, so the Portal has something to show and tests have a
/// catalog they did not have to build.
/// </summary>
/// <remarks>
/// Every fact comes from the declaration. This type turns names into ids, in an order the aggregates' rules accept, and
/// passes in what an aggregate cannot see for itself, as the Application layer does. Everything goes through the
/// constructors and mutators, never raw rows, so the invariants run and the domain events give an audit trail. One save
/// at the end, so a failure leaves an empty database, not a partial catalog that the idempotency check would skip.
/// </remarks>
public sealed class SampleDataSeeder(
    SampleDataConfig config,
    ICredentialProtector credentialProtector,
    ILogger<SampleDataSeeder> logger)
{
    /// <remarks>Not the administrator: that would put an operator's name on components they have never seen.</remarks>
    private static Guid Author => PlatformPrincipal.Id;

    public async Task SeedAsync(OrchestratorDbContext context, CancellationToken cancellationToken)
    {
        if (!config.Enabled)
            return;

        // The root group is the marker. Any of the seeded entities would do; this one is checked because it
        // is written first, so a run that failed part way through is still recognised as incomplete only if
        // it also failed to commit — which the single transaction below guarantees.
        if (await context.Groups.AnyAsync(group => group.Name == Northwind.RootGroup, cancellationToken))
        {
            logger.LogInformation(
                "Sample data is enabled and already present ({RootGroup} exists); nothing to seed.",
                Northwind.RootGroup);
            return;
        }

        logger.LogInformation("Seeding the {Company} sample organization.", Northwind.Company);

        var groups = SeedGroups(context);
        SeedUsers(context, groups);
        SeedWebhook(context, groups);

        var blueprints = SeedBlueprints(context, groups, EmulatedParents);
        var executionTargets = SeedExecutionTargets(context, groups);

        var businessDomains = SeedBusinessDomains(context, groups);
        var softwareSystems = SeedSoftwareSystems(context, groups, businessDomains);
        var apis = SeedApis(context, groups, softwareSystems);
        var resources = SeedResources(context, groups, softwareSystems, blueprints);

        // Environments before components: they depend on nothing a component brings, and one component's spec
        // names them — the one whose version walks a pipeline, so the designer and the Rollout tab have
        // something real to read.
        var environments = SeedEnvironments(context, groups, blueprints, executionTargets);
        SeedComponents(context, groups, softwareSystems, blueprints, apis, resources, environments, OnAzure);
        SeedResourceSpec(context, groups, blueprints, resources, environments);
        SeedDocumentation(context);

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Seeded the {Company} sample organization: {Groups} groups, {Users} users, {Domains} business "
            + "domains, {Systems} software systems, {Components} components, {Apis} APIs, {Resources} "
            + "resources, {Environments} environments.",
            Northwind.Company,
            Northwind.Groups.Length,
            Northwind.Users.Length,
            Northwind.BusinessDomains.Length,
            Northwind.SoftwareSystems.Length,
            Northwind.Components.Length,
            Northwind.Apis.Length,
            Resources.Length,
            Environments.Length);
    }

    // ── Documentation ──

    /// <summary>
    /// Points every seeded entity at its documentation (ADR021). Setting a source asks for a read, so the Docs tabs
    /// fill once the Worker has read the public repositories on the platform's first start.
    /// </summary>
    private static void SeedDocumentation(OrchestratorDbContext context)
    {
        IEnumerable<(EntityRef Subject, string Name)> seeded =
        [
            .. context.BusinessDomains.Local.Select(entity => (entity.ToRef(), entity.Name.ToString())),
            .. context.SoftwareSystems.Local.Select(entity => (entity.ToRef(), entity.Name.ToString())),
            .. context.Components.Local.Select(entity => (entity.ToRef(), entity.Name.ToString())),
            .. context.Apis.Local.Select(entity => (entity.ToRef(), entity.Name.ToString())),
            .. context.Resources.Local.Select(entity => (entity.ToRef(), entity.Name.ToString())),
            .. context.Blueprints.Local.Select(blueprint => (
                EntityRef.To(InfrastructureEntityTypes.Blueprint, blueprint.Id), blueprint.Name.ToString()))
        ];

        foreach (var (subject, name) in seeded)
        {
            if (SampleSources.DocumentationFor(subject.Type, name) is not var (repository, folder))
                continue;

            var documentation = Documentation.Of(subject, Author);
            documentation.SetSource(new DocumentationSource(repository, "main", folder), Author);
            context.Documentation.Add(documentation);
        }
    }

    // ── Organization ──

    private static Dictionary<string, Guid> SeedGroups(OrchestratorDbContext context)
    {
        var registry = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var declared in Northwind.Groups)
        {
            // A parent is resolved from what has already been written, so the declaration's order is the
            // tree's order. That is deliberate: the alternative is a second pass that re-parents every
            // group, which would put a "parent changed" entry in the audit trail of a group that never moved.
            var parentId = declared.Parent is null
                ? (Guid?)null
                : Resolve(registry, declared.Parent, "group");

            var group = new Group(
                declared.Name,
                declared.Description,
                parentGroupId: parentId,
                createdById: Author);

            context.Groups.Add(group);
            Register(registry, declared.Name, group.Id, "group");
        }

        return registry;
    }

    private void SeedUsers(OrchestratorDbContext context, IReadOnlyDictionary<string, Guid> groups)
    {
        // Tracked by id so membership can be attached without a query: the groups were added to the context
        // moments ago and are not in the database yet, so Find would have to search the change tracker
        // anyway.
        var groupsById = context.ChangeTracker.Entries<Group>()
            .Select(entry => entry.Entity)
            .ToDictionary(group => group.Id);

        // Written by the essential seeder, like the administrator below, and skipped the same way when one is
        // not there. Without a role an invited person accepts, signs in and holds no permission at all — the
        // group membership gives them reach to things they are then refused every action on.
        var roles = BuiltInRoles.All.ToDictionary(role => role.Name, role => role.Id, StringComparer.Ordinal);

        foreach (var declared in Northwind.Users)
        {
            // The constructor rather than CreateSeeded, which lands the account Active. Active was chosen
            // here so the sample would not render as a half-onboarded organization, and the cost of it was
            // that these people never reached Identity at all: provisioning is the only thing that creates a
            // sign-in account, and it declines anybody who is not Invited on the grounds that a registered
            // user's account already exists — which is true of everyone who arrives Active *except* these.
            // So the sample organization had members that Identity had never heard of.
            //
            // Invited is also what they honestly are. Nobody has accepted anything. The invitation goes to
            // the sample's domain: by default a reserved one, so it lands in the development mail catcher and
            // nowhere else; on an installation tried by real people, a domain whose aliases they read.
            //
            // The id is passed rather than left to be generated: Entity does not mint one, so a user built
            // without it would raise UserCreatedDomainEvent carrying Guid.Empty — and that event is what
            // writes the provisioning trigger.
            var user = new User(
                declared.Name,
                Address(declared.Mailbox),
                createdById: Author,
                id: Guid.CreateVersion7());

            if (context.Roles.Find(Resolve(roles, declared.Role, "role")) is { } role)
                user.AssignRole(role, Author);

            context.Users.Add(user);

            groupsById[Resolve(groups, declared.Group, "group")].AddMember(user, Author);

            if (declared.AlsoIn is { } above)
                groupsById[Resolve(groups, above, "group")].AddMember(user, Author);
        }

        AddAdministratorToTheOrganization(context, groups, groupsById);
    }

    /// <summary>
    /// Puts the bootstrap administrator in the organization's root group and in the squad that owns the platform's own
    /// things.
    /// </summary>
    /// <remarks>
    /// Holding every permission is not enough: a command also checks that the caller reaches the owning group (ADR006).
    /// Reach runs down the tree, so a member of the root group reaches what every team owns. Nothing is synchronised to
    /// Identity: <c>WorkflowTriggerMap</c> skips seeded principals, because mirroring this membership would strip the
    /// Administrator role that Identity gives this account.
    /// </remarks>
    private void AddAdministratorToTheOrganization(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlyDictionary<Guid, Group> groupsById)
    {
        // Written by the essential seeder before this one runs, so it is in the database rather than in the
        // change tracker — unlike everything else here.
        var administrator = context.Users.Local.FirstOrDefault(user => user.Id == GlobalAdminUser.Id)
            ?? context.Users.Find(GlobalAdminUser.Id);

        if (administrator is null)
            return;

        groupsById[Resolve(groups, Northwind.RootGroup, "group")].AddMember(administrator, Author);
        groupsById[Resolve(groups, Northwind.PlatformSquad, "group")].AddMember(administrator, Author);

        // One address in each state a group's can be in: the root's paused, the platform's for its own group only, the
        // squad's sending everything beneath it — so the Settings tab shows all three before anybody changes one.
        SeedAdministratorNotifications(context,
        [
            new SampleGroupAddress(BuiltInGroups.PlatformGroupId, BuiltInGroups.PlatformGroupName, IncludeSubgroups: false),
            new SampleGroupAddress(Resolve(groups, Northwind.RootGroup, "group"), Northwind.RootGroup, Paused: true),
            new SampleGroupAddress(Resolve(groups, Northwind.PlatformSquad, "group"), Northwind.PlatformSquad)
        ]);
    }

    /// <summary>
    /// Where the administrator's notifications go on a sample installation: their own email for every topic, and an
    /// address for each of their groups. All are connected already (ADR019).
    /// </summary>
    /// <remarks>
    /// So the walkthrough's mail lands in MailPit without anybody entering a code. Each address is connected with its
    /// own code, issued and entered here, so nothing is written that the model would refuse.
    /// </remarks>
    private void SeedAdministratorNotifications(OrchestratorDbContext context, IEnumerable<SampleGroupAddress> groups)
    {
        NotificationTopic[] every = Enum.GetValues<NotificationTopic>();
        var now = DateTimeOffset.UtcNow;

        context.NotificationDestinations.Add(NotificationDestination.PersonalEmail(GlobalAdminUser.Id, every, Author));

        foreach (var group in groups)
        {
            var address = Address(group.Name.ToLowerInvariant().Replace(' ', '-'));
            var destination = NotificationDestination.ForGroup(
                group.Id, new EmailAddress(address), every, group.IncludeSubgroups, Author);

            destination.IssueCode("sample", now);
            destination.Connect("sample", now, Author);

            if (group.Paused)
                destination.Pause(Author);

            context.NotificationDestinations.Add(destination);
        }
    }

    private sealed record SampleGroupAddress(Guid Id, string Name, bool IncludeSubgroups = true, bool Paused = false);

    private string Address(string mailbox) => $"{mailbox}@{config.EmailDomain.ToLowerInvariant()}";

    /// <summary>
    /// A webhook on the organization's root group, at the local webhook catcher. It is sent every event about anything
    /// beneath the group (ADR020).
    /// </summary>
    /// <remarks>
    /// So a fresh sample shows a webhook at work, in the Integrations tab and in the catcher. Nobody is shown its key:
    /// the catcher records signatures without checking them.
    /// </remarks>
    private void SeedWebhook(OrchestratorDbContext context, IReadOnlyDictionary<string, Guid> groups)
    {
        if (config.WebhookTesterUrl is not { Length: > 0 } url)
            return;

        const string name = "Webhook tester";
        var root = context.Groups.Local.Single(group => group.Id == Resolve(groups, Northwind.RootGroup, "group"));
        var key = context.Credentials.Add(
            WebhookSigningKeyIssuer.For(credentialProtector, root, name, WebhookSigningKeyIssuer.New(), Author)).Entity;

        context.Webhooks.Add(new Webhook(
            root.Id, name, Webhook.NormalizeUrl(url), key.Id,
            WebhookEventTypes.Subscribable.Select(type => type.Name), includeSubgroups: true,
            environmentIds: null, subjectIds: null, Author));
    }

    // ── Infrastructure ──

    /// <summary>
    /// An environment blueprint's slot level and the targets it generates. The slot level is a module package of its
    /// own at its own version, pinned to the digest that version was pushed as.
    /// </summary>
    private static BlueprintComposition? CompositionFor(
        SampleCatalog.Blueprint declared,
        IReadOnlySet<ExecutionTargetType> emulatedParents)
    {
        if (declared.SlotLevel is null && declared.Generates is null)
            return null;

        BlueprintTool? slot = null;

        if (declared.SlotLevel is { } module)
        {
            slot = BlueprintTool.For(
                ToolOf(declared),
                ArtifactSourceFor(declared.Tool, module.Module, module.VersionTag).WithDigest(module.Digest));
        }

        return new BlueprintComposition(
            slot,
            [
                .. (declared.Generates ?? []).Select(generation => new TargetGeneration(
                    generation.Level,
                    generation.Type,
                    MethodFor(generation, emulatedParents),
                    generation.Connection.ToDictionary(
                        field => field.Field,
                        field => ValueVocabulary.TryResolveConnectionReference(field.Reference, out var reference, out var error)
                            ? reference
                            : throw new InvalidOperationException(
                                $"'{declared.Name}' maps {field.Field} to '{field.Reference}': {error}"))))
            ]);
    }

    /// <summary>The sample's resources, built from the configured cloud's modules.</summary>
    private SampleCatalog.Resource[] Resources => Northwind.ResourcesOn(config.Cloud);

    /// <summary>Whether the sample is built on Azure, where it stops at the sandbox.</summary>
    /// <remarks>
    /// Production's stage is three D4s_v5 nodes, more than a trial subscription may run in a region, so on Azure its
    /// version stays a draft and nothing is placed or released there: a release walking into it would build the sandbox
    /// and then fail at production's queue.
    /// </remarks>
    private bool OnAzure => config.Cloud == SampleDataConfig.Azure;

    /// <summary>The sample's environments, on the configured cloud's landing zone.</summary>
    private SampleCatalog.Environment[] Environments => Northwind.EnvironmentsOn(
        config.Cloud,
        new Northwind.AzurePlacement(
            config.AzureLocation ?? Northwind.AzureRegion,
            config.AzureKubernetesVersion ?? Northwind.AzureKubernetesVersion,
            config.AzureNodeVmSize),
        config.IngressDomain,
        config.IngressPort);

    /// <summary>
    /// The generation's method, or the one it names for an emulator where the sample's parent target is one.
    /// </summary>
    private static CredentialMethod MethodFor(
        SampleCatalog.Generation generation,
        IReadOnlySet<ExecutionTargetType> emulatedParents) =>
        generation.EmulatorMethod is { } emulated
        && CredentialMethodRules.Of(generation.Method).ExchangesFrom is { } parent
        && emulatedParents.Contains(parent)
            ? emulated
            : generation.Method;

    /// <summary>The types of the sample's parent targets that are emulated, which the configuration decides.</summary>
    private HashSet<ExecutionTargetType> EmulatedParents =>
    [
        .. AwsEmulatorUrl is null ? [] : new[] { ExecutionTargetType.AwsAccount },
        .. config.AzureSubscriptionId is null ? new[] { ExecutionTargetType.AzureSubscription } : []
    ];

    /// <summary>
    /// Drafts a version, records its artifact as found at <paramref name="digest"/>, and publishes it. Every version
    /// takes this path, because publishing needs a check to have found the artifact.
    /// </summary>
    /// <remarks>
    /// The seed records the answer rather than waiting for one, because <c>LatestRunnable</c>, which a profile resolves
    /// through, leaves out anything unchecked. The check each draft asks for still runs against the real registry, and
    /// corrects the seed if it is wrong.
    /// </remarks>
    private static BlueprintVersion PublishChecked(
        Blueprint blueprint,
        SampleCatalog.Blueprint declared,
        string versionTag,
        BlueprintArtifactSource source,
        ToolChoice tool,
        string digest,
        string description,
        BlueprintComposition? composition,
        IReadOnlyCollection<Guid> runsOn)
    {
        var version = Draft(blueprint, declared, versionTag, source.WithDigest(digest), tool, description, composition, runsOn);

        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, message: null, digest, DateTimeOffset.UtcNow);
        RecordProviders(
            blueprint, version, declared.Type == BlueprintType.Environment ? EnvironmentLevel.Foundation : null,
            declared.Name);

        if (declared.SlotLevel is { } slotLevel && version is EnvironmentBlueprintVersion { HasSlotLevel: true })
            RecordProviders(blueprint, version, EnvironmentLevel.Slot, slotLevel.Module);

        blueprint.PublishVersion(version.Id, Author);

        return version;
    }

    /// <summary>Drafts a version with all its content, in the form its blueprint's type takes.</summary>
    private static BlueprintVersion Draft(
        Blueprint blueprint,
        SampleCatalog.Blueprint declared,
        string versionTag,
        BlueprintArtifactSource source,
        ToolChoice tool,
        string description,
        BlueprintComposition? composition,
        IReadOnlyCollection<Guid> runsOn) =>
        blueprint switch
        {
            EnvironmentBlueprint environment => environment.DraftNewVersion(
                versionTag, source, BlueprintTool.For(tool), description, Author, composition,
                BlueprintContracts.InputsFor(declared.Name), BlueprintContracts.OutputsFor(declared.Name),
                BlueprintContracts.DimensionsFor(declared.Name),
                SlotLevel(declared, composition) is { } slotModule ? BlueprintContracts.SlotInputsFor(slotModule) : null,
                SlotLevel(declared, composition) is { } slotLevel ? BlueprintContracts.SlotOutputsFor(slotLevel) : null),
            WorkloadBlueprint workload => LeavingOutOfDrift(
                workload,
                workload.DraftNewVersion(
                    versionTag, source, BlueprintTool.For(tool), description, Author,
                    BlueprintContracts.InputsFor(declared.Name), BlueprintContracts.OutputsFor(declared.Name), runsOn),
                declared.DriftIgnores),
            _ => throw new InvalidOperationException($"No sample draft for {Article.Before(blueprint.Type)} blueprint.")
        };

    /// <summary>A workload's draft, with what the sample says its drift check leaves out, if anything.</summary>
    private static BlueprintVersion LeavingOutOfDrift(
        WorkloadBlueprint workload, BlueprintVersion draft, ResourceDriftIgnore[]? ignores) =>
        ignores is null ? draft : workload.SetDraftDriftIgnores(draft.Id, ignores, Author);

    /// <summary>
    /// Records the providers a level's module needs, as the check a draft asks for would read them from the module's
    /// <c>versions.tf</c> (copied in <see cref="SampleSources.ModuleProviders"/>). Work with a seeded version then gets
    /// a target for each provider, like work with any other version.
    /// </summary>
    private static void RecordProviders(Blueprint blueprint, BlueprintVersion version, EnvironmentLevel? level, string module)
    {
        if (version.ToolAt(level) is not ModuleTool { Source: { } source }
            || !SampleSources.ModuleProviders.TryGetValue(module, out var requirements))
        {
            return;
        }

        blueprint.RecordDraftProviders(
            version.Id, level, new ProvidersRead(source.ToString(), source.Digest ?? "", requirements), Author);
    }

    /// <summary>The module an environment blueprint builds at each slot, if its version has a slot level.</summary>
    private static string? SlotLevel(SampleCatalog.Blueprint declared, BlueprintComposition? composition) =>
        composition?.SlotTool is not null && declared.SlotLevel is { } slotLevel ? slotLevel.Module : null;

    private static Dictionary<string, (Guid Id, BlueprintType Type, Guid CurrentVersionId)> SeedBlueprints(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlySet<ExecutionTargetType> emulatedParents)
    {
        var registry = new Dictionary<string, (Guid Id, BlueprintType Type, Guid CurrentVersionId)>(StringComparer.Ordinal);

        // Environment blueprints first: every other blueprint runs on one, and names it by id.
        foreach (var declared in Northwind.Blueprints.OrderBy(declared => declared.Type != BlueprintType.Environment))
        {
            var name = QualifiedName.Parse(declared.Name);

            IReadOnlyCollection<Guid> runsOn =
                [.. (declared.RunsOn ?? []).Select(environment => Resolve(registry, environment, "blueprint").Id)];

            var blueprint = Blueprint.For(
                declared.Type,
                name,
                declared.Tool,
                ownerId: Resolve(groups, declared.OwnerGroup, "group"),
                declared.Description,
                createdById: Author);

            // Pinned to a digest, and probed to the same one. That is what a healthy blueprint version looks
            // like: the tag says what to fetch and the digest says the tag has not moved since. Pinning one
            // and resolving another is the DigestMismatch state, which is a real thing to demonstrate but
            // not the state every blueprint should be in.
            var digest = declared.Digest;

            // Oldest first, and published before the runnable one below, because LatestRunnable orders by
            // PublishedAt. A deprecated version is still resolvable — that is what deprecation means — so it
            // competes for "current" on equal terms and would win it if it were stamped later. Seeding the
            // history in the order it happened is what keeps the newest version the current one.
            foreach (var superseded in declared.Superseded ?? [])
            {
                var previous = PublishChecked(
                    blueprint,
                    declared,
                    superseded.VersionTag,
                    ArtifactSourceFor(declared.Tool, declared.Name, superseded.VersionTag),
                    ToolOf(declared),
                    // A version never pushed has no digest of its own; it is pinned to the current one, which the
                    // availability recorded below then contradicts, as a check against the registry would.
                    superseded.Digest ?? digest,
                    $"{declared.Name} {superseded.VersionTag}.",
                    composition: null,
                    runsOn);

                // Gone since it was published — the state a check finds when a tag is deleted upstream.
                if (!superseded.Available)
                {
                    blueprint.RecordVersionAvailability(
                        previous.Id,
                        BlueprintVersionAvailability.NotFound,
                        message: "The tag no longer exists in the registry.",
                        resolvedDigest: null,
                        checkedAt: DateTimeOffset.UtcNow);
                }

                switch (superseded.Status)
                {
                    case VersionStatus.Deprecated:
                        blueprint.DeprecateVersion(previous.Id, superseded.Reason, Author);
                        break;
                    case VersionStatus.Withdrawn:
                        blueprint.WithdrawVersion(previous.Id, superseded.Reason, Author);
                        break;
                    default:
                        throw new InvalidOperationException(
                            $"'{superseded.VersionTag}' of '{declared.Name}' is superseded as " +
                            $"{superseded.Status}, which is not a state a published version reaches.");
                }
            }

            var version = PublishChecked(
                blueprint,
                declared,
                declared.VersionTag,
                ArtifactSourceFor(declared.Tool, declared.Name, declared.VersionTag),
                ToolOf(declared),
                digest,
                $"{declared.Name} {declared.VersionTag}.",
                CompositionFor(declared, emulatedParents),
                runsOn);

            // Last, so it sits at the top of a table read newest-first. No availability is recorded against
            // it, and that is the Draft state rather than an omission: a version is staged so that its
            // artifact can be checked *before* anything is allowed to pin it, and the check it asks for is the
            // one the worker performs once the platform is up.
            if (declared.StagedVersion is { } staged)
            {
                Draft(
                    blueprint,
                    declared,
                    staged,
                    ArtifactSourceFor(declared.Tool, declared.Name, staged).WithDigest(declared.StagedDigest ?? digest),
                    ToolOf(declared),
                    $"{declared.Name} {staged}.",
                    composition: null,
                    runsOn);
            }

            context.Blueprints.Add(blueprint);

            // The version is carried alongside the blueprint because an InstanceSpecVersion is
            // written against one: the author picks it, and the seeder's author picks the one it
            // just published. Nothing resolves through it — the spec version and the environment version decide
            // what a rollout renders — so this is the sample's answer to "which inputs was this
            // written against", not to "which chart will run".
            Register(registry, declared.Name, (blueprint.Id, declared.Type, version.Id), "blueprint");
        }

        return registry;
    }

    /// <summary>
    /// How <paramref name="declared"/>'s levels are applied. The platform keeps a sample module's state, except for one
    /// that keeps it in the bucket of the account each environment binds for <c>aws</c>. So both paths are used.
    /// </summary>
    private static ToolChoice ToolOf(SampleCatalog.Blueprint declared) =>
        new(declared.Tool, declared.ToolVersion,
            declared.StateInBucket ? new S3State(new TargetKey(ExecutionTargetType.AwsAccount)) : null);

    /// <summary>Where a blueprint's artifact lives, derived from its tool rather than declared per blueprint.</summary>
    /// <remarks>
    /// Derived, so no entry can name a registry path that does not match its tool. Each package is one chart or one
    /// module, so there is no path inside it.
    /// </remarks>
    /// <param name="name">The blueprint's qualified name, or a slot level's module path, which names its package.</param>
    private static BlueprintArtifactSource ArtifactSourceFor(
        BlueprintToolType tool, string name, string versionTag) =>
        new OciSource(
            registry: tool == BlueprintToolType.Helm ? SampleSources.ChartsRegistry : SampleSources.ModulesRegistry,
            package: SampleSources.PackageFor(tool, name),
            tag: versionTag);

    private List<ExecutionTarget> SeedExecutionTargets(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups)
    {
        var targets = new List<ExecutionTarget>();

        targets.AddRange(config.Cloud == SampleDataConfig.Azure
            ? SeedAzureSubscriptions(context, groups)
            : SeedAwsAccounts(context, groups));

        context.ExecutionTargets.AddRange(targets);
        return targets;
    }

    /// <summary>The emulator's address for the sample's AWS accounts, or null where they are a real account.</summary>
    private string? AwsEmulatorUrl => config.AwsAccountId is null ? config.EmulatorEndpointUrl : null;

    /// <summary>
    /// The two AWS accounts: the emulator's, or one real account that both name, reached as a role or as each pod's own
    /// identity, so no secret is seeded for it.
    /// </summary>
    private List<ExecutionTarget> SeedAwsAccounts(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups)
    {
        var targets = new List<ExecutionTarget>();
        var credentialOwner = Resolve(groups, Northwind.EmulatorCredentialOwner, "group");
        var emulatorUrl = AwsEmulatorUrl;

        var credential = emulatorUrl is null ? RealAccountCredential() : EmulatorCredential();
        context.Credentials.Add(credential);

        foreach (var declared in Northwind.AwsAccounts)
        {
            var ownerId = Resolve(groups, declared.OwnerGroup, "group");
            var name = declared.Name.Split('/')[^1];

            targets.Add(ExecutionTarget.Register(
                QualifiedName.Parse(declared.Name),
                // The emulator's, so a fresh installation can provision something without anybody owning an AWS bill.
                // The endpoint is what marks it emulated.
                ExecutionTargetConnection.For(
                    declared.Type,
                    accountId: config.AwsAccountId ?? declared.AccountId,
                    emulatorUrl: emulatorUrl,
                    usePathStyle: emulatorUrl is not null),
                // The chain is the owner alone: the seeded credential is owned beside the accounts, and nothing is
                // saved yet for an ancestor lookup to read.
                credential,
                [ownerId],
                ownerId: ownerId,
                declared.Description,
                declared.Capabilities,
                // A bucket's name is unique across AWS, so a real account's carries the account's id.
                stateStore: new StateBucket(
                    config.AwsAccountId is { } account ? $"lembos-tfstate-{account}-{name}" : $"lembos-tfstate-{name}",
                    Northwind.HomeRegion),
                createdById: Author));
        }

        return targets;

        // Checked at the emulator, as the accounts that name it are reached there.
        Credential EmulatorCredential() => config.EmulatorRoleArn is { } role
            ? Credential.Register(
                QualifiedName.Parse(Northwind.EmulatorCredential),
                new AwsRoleIdentity(role, emulatorUrl: emulatorUrl),
                secret: null,
                credentialOwner,
                "A role in the local AWS emulator, assumed from the Orchestrator's own key there. A real account names "
                + "a role of its own, or an access key.",
                Author)
            : Credential.Register(
                QualifiedName.Parse(Northwind.EmulatorCredential),
                new AwsAccessKeyIdentity("floci", emulatorUrl: emulatorUrl),
                credentialProtector.Protect(new CredentialMaterial(Token: "floci")),
                credentialOwner,
                "The local AWS emulator's access key. It accepts any key; a real account names its own credential.",
                Author);

        Credential RealAccountCredential() => config.AwsRoleArn is { } role
            ? Credential.Register(
                QualifiedName.Parse(Northwind.AwsRoleCredential),
                new AwsRoleIdentity(role),
                secret: null,
                credentialOwner,
                "A role in the account, which the Orchestrator assumes for each session. Its trust policy lets the "
                + "platform in.",
                Author)
            : Credential.Register(
                QualifiedName.Parse(Northwind.AwsAmbientCredential),
                new AwsAmbientIdentity(),
                secret: null,
                credentialOwner,
                "The identity the platform's pods run with, such as an IRSA role.",
                Author);
    }

    /// <summary>
    /// The two Azure targets, both naming one subscription: the emulator's, signed in to as its development app, or a
    /// real one, reached as the managed identity the platform runs with, so no secret is seeded.
    /// </summary>
    /// <remarks>
    /// On a real subscription the identity needs Contributor and User Access Administrator, which the landing zone's role
    /// assignments need. Everything built there is billed.
    /// </remarks>
    private List<ExecutionTarget> SeedAzureSubscriptions(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups)
    {
        var credentialOwner = Resolve(groups, Northwind.EmulatorCredentialOwner, "group");
        var emulatorUrl = config.AzureSubscriptionId is null ? config.AzureEmulatorEndpointUrl : null;

        var credential = emulatorUrl is not null
            ? Credential.Register(
                QualifiedName.Parse(Northwind.AzureEmulatorCredential),
                new AzureServicePrincipalIdentity(Northwind.AzureEmulatorTenant, Northwind.AzureEmulatorApp, emulatorUrl),
                credentialProtector.Protect(new CredentialMaterial(Token: Northwind.AzureEmulatorSecret)),
                credentialOwner,
                "The local Azure emulator's development app. It accepts any secret; a real subscription names its own "
                + "service principal or a managed identity.",
                Author)
            : Credential.Register(
                QualifiedName.Parse(Northwind.AzureAmbientCredential),
                new AzureAmbientIdentity(config.AzureClientId, config.AzureTenantId),
                secret: null,
                credentialOwner,
                "The managed identity the platform runs with, federated with its pods' service accounts.",
                Author);

        context.Credentials.Add(credential);

        return
        [
            .. Northwind.AzureSubscriptions.Select(declared =>
            {
                var ownerId = Resolve(groups, declared.OwnerGroup, "group");

                return ExecutionTarget.Register(
                    QualifiedName.Parse(declared.Name),
                    ExecutionTargetConnection.For(
                        declared.Type, config.AzureSubscriptionId ?? declared.AccountId, emulatorUrl),
                    credential,
                    [ownerId],
                    ownerId,
                    declared.Description,
                    declared.Capabilities,
                    stateStore: null,
                    createdById: Author);
            })
        ];
    }

    // ── Catalog ──

    private static Dictionary<string, (Guid Id, BusinessDomainType Type)> SeedBusinessDomains(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups)
    {
        var registry = new Dictionary<string, (Guid Id, BusinessDomainType Type)>(StringComparer.Ordinal);

        foreach (var declared in Northwind.BusinessDomains)
        {
            // The parent's type travels with its id because a BusinessDomain cannot load its own parent, and
            // the nesting rule — a parent must be strictly broader — is checked against it. Passing it here
            // is what makes the seeded tree prove the rule rather than sidestep it.
            Guid? parentId = null;
            BusinessDomainType? parentType = null;

            if (declared.Parent is not null)
            {
                var parent = Resolve(registry, declared.Parent, "business domain");
                parentId = parent.Id;
                parentType = parent.Type;
            }

            var businessDomain = new BusinessDomain(
                QualifiedName.Parse(declared.Name),
                ownerId: Resolve(groups, declared.OwnerGroup, "group"),
                declared.Type,
                parentBusinessDomainId: parentId,
                parentType: parentType,
                metadata: new CatalogMetadata(declared.Description, null, null),
                createdById: Author);

            context.BusinessDomains.Add(businessDomain);
            Register(registry, declared.Name, (businessDomain.Id, declared.Type), "business domain");
        }

        return registry;
    }

    private static Dictionary<string, Guid> SeedSoftwareSystems(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlyDictionary<string, (Guid Id, BusinessDomainType Type)> businessDomains)
    {
        var registry = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var declared in Northwind.SoftwareSystems)
        {
            var system = new SoftwareSystem(
                QualifiedName.Parse(declared.Name),
                ownerId: Resolve(groups, declared.OwnerGroup, "group"),
                businessDomainId: Resolve(businessDomains, declared.BusinessDomain, "business domain").Id,
                metadata: new CatalogMetadata(declared.Description, declared.Tags, null),
                createdById: Author);

            context.SoftwareSystems.Add(system);
            Register(registry, declared.Name, system.Id, "software system");
        }

        return registry;
    }

    private static Dictionary<string, Guid> SeedApis(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlyDictionary<string, Guid> softwareSystems)
    {
        var registry = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var declared in Northwind.Apis)
        {
            var api = new Api(
                QualifiedName.Parse(declared.Name),
                ownerId: Resolve(groups, declared.OwnerGroup, "group"),
                declared.Type,
                declared.Lifecycle,
                softwareSystemId: Resolve(softwareSystems, declared.SoftwareSystem, "software system"),
                metadata: new CatalogMetadata(
                    declared.Description,
                    declared.Tags,
                    [SampleSources.ForApi(declared.Name)]),
                createdById: Author);

            // Published rather than drafted, so CurrentSpec answers with something. An Api whose spec is
            // still a draft is a legitimate state and an unhelpful sample: every consumer-facing view would
            // render "no specification" for the whole catalog.
            //
            // Oldest first, and referenced rather than carried. The documents live in the sample
            // organisation's public apps repository, which serves them raw with the CORS header the
            // browser-side explorer needs — so the seed names where each one is instead of holding a second
            // copy that would drift from the first.
            var published = new List<ApiSpecVersion>();

            foreach (var versionTag in declared.SpecVersions)
            {
                published.Add(api.PublishSpecVersion(
                    versionTag,
                    content: null,
                    contentType: SpecFormats.ContentTypeFor(declared.Type),
                    url: SampleSources.SpecUrl(declared.Name, versionTag, declared.Type),
                    description: $"{declared.Name} {versionTag}.",
                    publishedByUserId: Author));
            }

            // Everything but the newest is deprecated: still resolvable, because whatever pinned it must
            // keep working, but no longer what something new should choose. Left all-published, every
            // version would report IsPreferred and the distinction the model draws would be invisible.
            foreach (var superseded in published.Take(published.Count - 1))
            {
                api.DeprecateVersion(
                    superseded.Id,
                    $"Superseded by {declared.SpecVersions[^1]}.",
                    Author);
            }

            context.Apis.Add(api);
            Register(registry, declared.Name, api.Id, "api");
        }

        return registry;
    }

    private Dictionary<string, Guid> SeedResources(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlyDictionary<string, Guid> softwareSystems,
        IReadOnlyDictionary<string, (Guid Id, BlueprintType Type, Guid CurrentVersionId)> blueprints)
    {
        var registry = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var declared in Resources)
        {
            var blueprint = Resolve(blueprints, declared.Blueprint, "blueprint");

            var resource = new Resource(
                QualifiedName.Parse(declared.Name),
                ownerId: Resolve(groups, declared.OwnerGroup, "group"),
                blueprint.Id,
                blueprint.Type,
                softwareSystemId: Resolve(softwareSystems, declared.SoftwareSystem, "software system"),
                dependencies:
                [
                    .. declared.DependsOn
                        .Select(target => CatalogDependency.OnResource(Resolve(registry, target, "resource")))
                ],
                metadata: new CatalogMetadata(
                    declared.Description,
                    declared.Tags,
                    // The Terraform module that provisions it.
                    [SampleSources.ForResource(declared.Blueprint)]),
                createdById: Author);

            context.Resources.Add(resource);
            Register(registry, declared.Name, resource.Id, "resource");
        }

        return registry;
    }

    private static void SeedComponents(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlyDictionary<string, Guid> softwareSystems,
        IReadOnlyDictionary<string, (Guid Id, BlueprintType Type, Guid CurrentVersionId)> blueprints,
        IReadOnlyDictionary<string, Guid> apis,
        IReadOnlyDictionary<string, Guid> resources,
        IReadOnlyList<DeliveryEnvironment> environments,
        bool onAzure)
    {
        var registry = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var declared in Northwind.Components)
        {
            var blueprint = Resolve(blueprints, declared.Blueprint, "blueprint");

            var component = new Component(
                QualifiedName.Parse(declared.Name),
                ownerId: Resolve(groups, declared.OwnerGroup, "group"),
                blueprint.Id,
                blueprint.Type,
                declared.Lifecycle,
                parentComponentId: declared.Parent is null
                    ? null
                    : Resolve(registry, declared.Parent, "component"),
                softwareSystemId: Resolve(softwareSystems, declared.SoftwareSystem, "software system"),
                dependencies: DependenciesFor(declared, apis, resources, registry),
                metadata: new CatalogMetadata(
                    declared.Description,
                    declared.Tags,
                    // The archetype this component is an instance of. Null for a blueprint with no
                    // application behind it, which is a link simply not offered rather than a broken one.
                    [.. SampleSources.ForComponent(declared.Blueprint) is { } source ? new[] { source } : []]),
                createdById: Author);

            context.Components.Add(component);
            Register(registry, declared.Name, component.Id, "component");

            var spec = SpecFor(
                declared, component.Id, blueprint.CurrentVersionId, groups, environments,
                DependencyValuesFor(declared, resources, registry), onAzure);

            if (spec is not null)
                context.InstanceSpecs.Add(spec);

            if (ArtifactFor(declared, component) is { } artifact)
                context.Artifacts.Add(artifact);
        }
    }

    /// <summary>The build this component would deploy, where one is published for it.</summary>
    /// <remarks>
    /// The sample has no CI, so without these no placement could pin an artifact. <c>Artifacts</c> is unique on
    /// <c>(Repository, Digest)</c>, so each build is in a repository of its own (see
    /// <c>SampleSources.ComponentImage</c>). Unsigned and without an SBOM, because neither exists for these images.
    /// </remarks>
    private static Artifact? ArtifactFor(SampleCatalog.Component declared, Component component)
    {
        if (SampleSources.ImageFor(declared.Name) is not { } image)
            return null;

        return new Artifact(
            component.ToRef(),
            image.Repository,
            image.Digest,
            image.Tag,
            new ArtifactProvenance(
                SampleSources.Repository,
                SampleSources.AppsCommit,
                // The tag the publish ran from. Recorded for readability beside the commit, which is the
                // half that cannot move.
                sourceRef: SampleSources.AppsTag,
                buildRef: SampleSources.AppsPublishRun),
            ownerId: component.OwnerId,
            createdById: Author);
    }

    /// <summary>The component's declaration of what it needs to run, or null where it has not written one.</summary>
    /// <remarks>
    /// Only production and beta components have one, so the Portal's "no spec declared" state can be seen in the
    /// sample. <see cref="HistoricSpecComponent"/> has a version history: a superseded version that still resolves for
    /// what pinned it, and a draft that nothing resolves through yet.
    /// </remarks>
    private static InstanceSpec? SpecFor(
        SampleCatalog.Component declared,
        Guid componentId,
        Guid blueprintVersionId,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlyList<DeliveryEnvironment> environments,
        Func<IReadOnlyList<InputValue>> dependencyValues,
        bool onAzure)
    {
        // Compared by value, not matched: LifecycleStage is a closed value object rather than an enum, so
        // there are no constants for a pattern to test against.
        if (declared.Lifecycle != LifecycleStage.Production && declared.Lifecycle != LifecycleStage.Beta)
            return null;

        var carriesHistory = declared.Name == HistoricSpecComponent;

        // Rebuilt per version rather than shared between them. An InputValue is a tracked entity:
        // handing one instance to three versions of the same spec makes three rows point at one
        // tracked object, and EF resolves that by writing none of them.
        List<InputValue> Shape(int replicaBump = 0) =>
        [
            .. InstanceSpecShapes.For(declared.Blueprint).Select(value => InputValue.Literal(
                value.Name,
                // The one version that carries history raises whatever number its blueprint asked
                // for, so the sample has a spec whose successor visibly differs.
                value.Name == "replicas" && replicaBump > 0
                    ? (int.Parse(value.Json) + replicaBump).ToString()
                    : value.Json)),
            // What it depends on, read where it runs — rebuilt per version for the reason the rest is.
            .. dependencyValues()
        ];

        var writtenAgainst = EntityRef.To(
            InstanceSpecVersion.BlueprintVersionRefType, blueprintVersionId);

        var spec = new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Component, componentId),
            ownerId: Resolve(groups, declared.OwnerGroup, "group"),
            createdById: Author);

        // Published in order, oldest first. A deprecated version is still resolvable, so it competes for
        // EffectiveVersion on equal terms — and the sequence assigned as each version is added is what
        // settles that when two land in the same timer tick.
        if (carriesHistory)
        {
            var first = Shape();

            var superseded = spec.PublishNewVersion(
                versionTag: "1.0.0",
                blueprintVersionRef: writtenAgainst,
                description: "The first statement of what this needs.",
                inputValues: first,
                publishedByUserId: Author);

            spec.DeprecateVersion(
                superseded.Id, "Superseded by 1.1.0, which raises the replica floor.", Author);
        }

        var walksPipeline = declared.Name == PipelineSpecComponent && !onAzure;
        var inChain = SandboxChain.Contains(declared.Name) || declared.Name == PipelineSpecComponent;
        var sandbox = environments.Where(environment => environment.Stage == EnvironmentStage.Development).ToList();

        // The one that walks every environment carries its settings too, so the sample shows configuration as what
        // it is — the spec's values, Common beneath production's (ADR014).
        var effective = declared.Name == PipelineSpecComponent
            ? [.. Shape(), InputValue.Literal("config", CartSettings)]
            : Shape();

        spec.PublishNewVersion(
            versionTag: carriesHistory ? "1.1.0" : "1.0.0",
            blueprintVersionRef: writtenAgainst,
            description: walksPipeline
                ? $"What {declared.Name} needs to run, from the sandbox to production, one stage at a time."
                : inChain
                    ? $"What {declared.Name} needs to run, and what it depends on — in the sandbox."
                    : $"What {declared.Name} needs to run.",
            inputValues: effective,
            publishedByUserId: Author,
            intent: walksPipeline ? IntentEverywhere(environments, CartLogLevelInProduction)
                : inChain ? IntentEverywhere(sandbox)
                : null,
            releaseGraph: walksPipeline ? PipelineThrough(environments)
                : inChain ? PipelineThrough(sandbox)
                : null);

        if (carriesHistory)
        {
            // No availability to wait on, unlike a blueprint version — a spec draft is simply written and
            // not in force, which is the state the version table needs one row in to be worth reading.
            var staged = Shape(replicaBump: 1);

            spec.DraftNewVersion(
                versionTag: "2.0.0-rc.1",
                blueprintVersionRef: writtenAgainst,
                description: "Raising the replica floor ahead of the seasonal peak. Not in force yet.",
                inputValues: staged,
                createdByUserId: Author);
        }

        return spec;
    }

    /// <summary>
    /// The components placed in the sandbox to show what dependencies do: the order service and its publisher sharing
    /// the order ledger, and the checkout backend calling the order service and keeping baskets in the session cache.
    /// </summary>
    /// <remarks>
    /// The sandbox alone, so a fresh installation builds at most one environment's worth. It builds nothing until a
    /// person releases a component from a build.
    /// </remarks>
    private static readonly HashSet<string> SandboxChain = new(StringComparer.Ordinal)
    {
        "ordering/order-api", "ordering/order-event-publisher", "checkout/checkout-bff"
    };

    /// <summary>
    /// What a component's spec reads from what it depends on, where the component runs (ADR014). Each resource gives an
    /// endpoint and a credential path as a binding. Each web service it calls gives an upstream.
    /// </summary>
    /// <remarks>
    /// Derived from the declared <c>DependsOn</c> edges, because the edge already says it. Only a web service is an
    /// upstream, because only its blueprint publishes a <c>clusterEndpoint</c>. Returned as a builder, because each
    /// version needs input values of its own (see <c>Shape</c>).
    /// </remarks>
    private static Func<IReadOnlyList<InputValue>> DependencyValuesFor(
        SampleCatalog.Component declared,
        IReadOnlyDictionary<string, Guid> resources,
        IReadOnlyDictionary<string, Guid> components) => () =>
    {
        var values = new List<InputValue>();

        foreach (var target in declared.DependsOn)
        {
            var handle = Handle(target);

            if (resources.TryGetValue(target, out var resourceId))
            {
                var resource = EntityRef.To(CatalogEntityTypes.Resource, resourceId);
                values.Add(InputValue.From($"resourceBindings.{handle}.endpoint", ValueReference.ToDependency(resource, "endpoint")));
                values.Add(InputValue.From($"resourceBindings.{handle}.port", ValueReference.ToDependency(resource, "port")));
                values.Add(InputValue.From($"resourceBindings.{handle}.secretRef", ValueReference.ToDependency(resource, "secret_ref")));
            }
            else if (components.TryGetValue(target, out var componentId)
                     && Northwind.Components.Single(component => component.Name == target).Blueprint == Northwind.Service)
            {
                values.Add(InputValue.From(
                    $"upstreams.{handle}",
                    ValueReference.ToDependency(EntityRef.To(CatalogEntityTypes.Component, componentId), "clusterEndpoint")));
            }
        }

        return values;
    };

    /// <summary>A dependency's handle: its name, camel-cased. <c>ordering/orders-db</c> is <c>ordersDb</c>.</summary>
    private static string Handle(string qualifiedName)
    {
        var parts = qualifiedName[(qualifiedName.LastIndexOf('/') + 1)..].Split('-', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Select((part, index) => index == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));
    }

    /// <summary>The resources whose spec decides where each is placed and how it may be removed.</summary>
    /// <remarks>
    /// Applying a resource spec asks for the deploys its placements need, and a teardown reads its retention (ADR005).
    /// Drafts, not published: publishing starts a release (ADR015), and the first release should be a person's action,
    /// not one that races the environments' first builds at startup.
    /// </remarks>
    private void SeedResourceSpec(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlyDictionary<string, (Guid Id, BlueprintType Type, Guid CurrentVersionId)> blueprints,
        IReadOnlyDictionary<string, Guid> resources,
        IReadOnlyList<DeliveryEnvironment> environments)
    {
        var sandbox = environments.Where(environment => environment.Stage == EnvironmentStage.Development).ToList();

        foreach (var (name, everywhere, description, retention, sizeOnAzure) in SpecDrivenResources)
        {
            var declared = Resources.Single(resource => resource.Name == name);
            var blueprint = Resolve(blueprints, declared.Blueprint, "blueprint");

            var spec = new InstanceSpec(
                InstanceSpecType.Resource,
                EntityRef.To(CatalogEntityTypes.Resource, Resolve(resources, declared.Name, "resource")),
                ownerId: Resolve(groups, declared.OwnerGroup, "group"),
                createdById: Author);

            spec.DraftNewVersion(
                versionTag: "1.0.0",
                blueprintVersionRef: EntityRef.To(
                    InstanceSpecVersion.BlueprintVersionRefType, blueprint.CurrentVersionId),
                description: description,
                createdByUserId: Author,
                inputValues: OnAzure && sizeOnAzure is not null
                    ? [InputValue.Literal("size_class", $"\"{sizeOnAzure}\"")]
                    : null,
                intent: IntentEverywhere(everywhere && !OnAzure ? environments : sandbox),
                retention: retention());

            context.InstanceSpecs.Add(spec);
        }
    }

    /// <summary>
    /// The resources whose spec versions decide their placements and their retention. Each is placed where the
    /// components that read it run.
    /// </summary>
    /// <remarks>
    /// The session cache has no deletion protection and a short grace, because losing it does no harm. The ledger is
    /// not protected and takes no final snapshot either, so a sandbox can still be cleared: a final snapshot would have
    /// to be deleted by hand before the next teardown could take one with the same name. Each retention is built per
    /// spec, because two specs cannot share an owned value. On Azure the ledger asks for the medium class: the small
    /// one means a Burstable server, which a trial subscription was refused where Azure listed it as offered.
    /// </remarks>
    private static readonly (string Name, bool Everywhere, string Description, Func<RetentionPolicy> Retention, string? SizeOnAzure)[] SpecDrivenResources =
    [
        ("checkout/checkout-session-cache", true,
            "Where checkout/checkout-session-cache stands: beside the cart, in every slot it runs in.",
            () => new RetentionPolicy(deletionProtected: false, orphanGrace: TimeSpan.FromMinutes(2), snapshotBeforeDecommission: false),
            null),
        ("ordering/orders-db", false,
            "Where ordering/orders-db stands: in the sandbox, beside the order service and its publisher.",
            () => new RetentionPolicy(deletionProtected: false, orphanGrace: TimeSpan.FromMinutes(10), snapshotBeforeDecommission: false),
            "medium")
    ];

    /// <summary>The component whose spec carries a history rather than one published version.</summary>
    private const string HistoricSpecComponent = "ordering/order-api";

    /// <summary>The component whose version names every environment and walks a pipeline through them.</summary>
    /// <remarks>
    /// Without one version that carries intent and a graph, the distribution matrix uses its fallback and the release
    /// path is always empty (ADR005). It is the component that carries its archetype's build, so a release of it has
    /// something to walk.
    /// </remarks>
    private const string PipelineSpecComponent = "checkout/cart-service";

    /// <summary>What the cart is configured with everywhere.</summary>
    private const string CartSettings = """{"LOG_LEVEL":"info","CART_TTL_MINUTES":"30"}""";

    /// <summary>Production's layer: one changed setting, merged over Common's entry by entry.</summary>
    private const string CartLogLevelInProduction = "\"warn\"";

    /// <summary>
    /// Every slot of every given environment, by name, as "run everywhere" writes it. Production gets its own log level
    /// when one is given.
    /// </summary>
    private static PlacementIntent IntentEverywhere(
        IReadOnlyList<DeliveryEnvironment> environments, string? productionLogLevel = null) =>
        PlacementIntent.Of(
        [
            .. environments.Select(environment => productionLogLevel is not null && environment.Stage.IsProduction
                ? new PlacementIntentEntry(
                    environment.ToRef(), [.. environment.Slots.Select(slot => slot.Name)],
                    inputOverrides: [InputValue.Literal("config.LOG_LEVEL", productionLogLevel)], hasEnvironmentLayer: true,
                    environmentRules: [InputMergeRule.Merge("config")])
                : new PlacementIntentEntry(environment.ToRef(), [.. environment.Slots.Select(slot => slot.Name)]))
        ]);

    /// <summary>
    /// The pipeline the designer would draw for <see cref="IntentEverywhere"/>: one stop per environment in stage
    /// order, so production is reached only through the stages below it. Each environment's slots go in the order it
    /// gives them.
    /// </summary>
    /// <remarks>Written in the designer's key scheme, so the builder draws it as its own graph.</remarks>
    private static ReleaseGraph PipelineThrough(IReadOnlyList<DeliveryEnvironment> environments)
    {
        var nodes = new List<ReleaseNode>();
        var edges = new List<ReleaseEdge>();
        string? previous = null;

        foreach (var environment in environments.OrderBy(environment => environment.Stage.Order))
        {
            var key = environment.Name.ToString().Replace('/', '-');

            nodes.Add(new ReleaseNode(key, environment.ToRef()));
            edges.Add(new ReleaseEdge(previous, key));
            previous = key;
        }

        return new ReleaseGraph(nodes, edges);
    }

    /// <summary>Turns a component's declared edges into <see cref="CatalogDependency"/> values.</summary>
    /// <remarks>
    /// <c>DependsOn</c> mixes components and resources. A component is found only if it was declared earlier, and the
    /// error says so.
    /// </remarks>
    private static List<CatalogDependency> DependenciesFor(
        SampleCatalog.Component declared,
        IReadOnlyDictionary<string, Guid> apis,
        IReadOnlyDictionary<string, Guid> resources,
        IReadOnlyDictionary<string, Guid> components)
    {
        var dependencies = new List<CatalogDependency>();

        dependencies.AddRange(declared.Provides
            .Select(target => CatalogDependency.Provides(Resolve(apis, target, "api"))));

        dependencies.AddRange(declared.Consumes
            .Select(target => CatalogDependency.Consumes(Resolve(apis, target, "api"))));

        foreach (var target in declared.DependsOn)
        {
            if (components.TryGetValue(target, out var componentId))
            {
                dependencies.Add(CatalogDependency.OnComponent(componentId));
            }
            else if (resources.TryGetValue(target, out var resourceId))
            {
                dependencies.Add(CatalogDependency.OnResource(resourceId));
            }
            else
            {
                throw new InvalidOperationException(
                    $"Component '{declared.Name}' depends on '{target}', which is neither a declared "
                    + "resource nor a component declared before it. Check the spelling, or move it earlier "
                    + $"in {nameof(Northwind)}.{nameof(Northwind.Components)}.");
            }
        }

        return dependencies;
    }

    // ── Delivery ──

    private IReadOnlyList<DeliveryEnvironment> SeedEnvironments(
        OrchestratorDbContext context,
        IReadOnlyDictionary<string, Guid> groups,
        IReadOnlyDictionary<string, (Guid Id, BlueprintType Type, Guid CurrentVersionId)> blueprints,
        IReadOnlyList<ExecutionTarget> executionTargets)
    {
        var seeded = new List<DeliveryEnvironment>();

        foreach (var declared in Environments)
        {
            var target = executionTargets.Single(candidate => candidate.Name.ToString() == declared.Target);

            var environment = new DeliveryEnvironment(
                QualifiedName.Parse(declared.Name),
                declared.Type,
                declared.Stage,
                ownerId: Resolve(groups, declared.OwnerGroup, "group"),
                declared.Description,
                createdById: Author);

            // Every slot the sample declares, including the implicit one. A version declaring none is
            // given the single default slot by the aggregate, so naming it explicitly is only needed
            // where the sample says so.
            //
            // Production slots are rolled out to one after another, in declared order — the first is the
            // canary, and each slot depends on the one before it. Every other environment's slots go together.
            var slots = declared.Slots
                .Select((slot, index) => new SlotDefinition(
                    slot.Name,
                    [.. slot.Dimensions.Select(SlotDimension.Parse)],
                    outputOverrides: null,
                    // None throughout: every slot inherits its environment's accounts, which is the norm
                    // and the only shape the version permits — cross-target slots are opt-in and none of
                    // these opts in.
                    targets: null,
                    inputValues: (slot.Inputs ?? [])
                        .Select(input => InputValue.Literal(input.Name, input.Json)),
                    dependsOn: declared.Stage.IsProduction && index > 0 ? [declared.Slots[index - 1].Name] : null))
                .ToList();

            // Production and everything below it are different accounts, named outright. There is no
            // capability meaning "not production", so the two-tier estate is expressed by which
            // account an environment names — which is also the fact somebody signed a contract for.
            //
            // Production additionally requires the capabilities its account advertises. That is a
            // publish-time assertion rather than a search: it refuses a version pointed at an account
            // that has not been attested, instead of quietly finding a different one.

            // The environment blueprint, pinned to the version the seeder just published for it. Named by the
            // blueprint's qualified name in the catalog and resolved to a version id here, which is the
            // same indirection every other reference in the sample uses — and the reason a typo in the
            // catalog is a startup failure rather than an environment pinned to nothing.
            var blueprint = EntityRef.To(
                InfrastructureEntityTypes.BlueprintVersion,
                Resolve(blueprints, declared.Blueprint, "blueprint").CurrentVersionId);

            EnvironmentTarget[] targets = [new EnvironmentTarget(target.ToRef(), target.Type, region: declared.Region)];
            string[]? capabilities = declared.Stage.IsProduction ? [HardenedRuntimeCapability, BackupEnabledCapability] : null;
            EnvironmentOutput[] outputs =
                [.. (declared.Outputs ?? []).Select(output => new EnvironmentOutput(output.Name, output.Json))];
            InputValue[] inputs = [.. (declared.Inputs ?? []).Select(input => InputValue.Literal(input.Name, input.Json))];

            context.Environments.Add(environment);
            seeded.Add(environment);

            // A draft has nothing in force, so no slot is realised and nothing is planned (see OnAzure).
            if (OnAzure && declared.Stage.IsProduction)
            {
                environment.DraftNewVersion(
                    "1.0.0", blueprint, targets, capabilities, allowsCrossTargetSlots: false, slots, outputs, inputs,
                    "What this environment is made of.", createdByUserId: Author);
                continue;
            }

            var version = environment.PublishNewVersion(
                versionTag: "1.0.0",
                blueprintVersionRef: blueprint,
                targets: targets,
                requiredCapabilities: capabilities,
                allowsCrossTargetSlots: false,
                slots: slots,
                declaredOutputs: outputs,
                inputValues: inputs,
                description: "What this environment is made of.",
                publishedByUserId: Author);

            RealiseSlots(context, environment, version);
        }

        return seeded;
    }

    /// <summary>Gives every declared slot a realisation, bound to a target its version's requirement admits.</summary>
    /// <remarks>
    /// Placement refuses an environment with no schedulable slots. Nothing is observed, so the foundation and each slot
    /// stay pending until a provision builds them. Publishing asks for a plan per environment, and nothing is applied
    /// until a person approves one. <c>RealizationOutputs</c> stays empty until then.
    /// </remarks>
    private static void RealiseSlots(
        OrchestratorDbContext context,
        DeliveryEnvironment environment,
        EnvironmentVersion version)
    {
        // The landing zone every slot stands on, pending like them until a provision builds it.
        context.FoundationInstances.Add(new FoundationInstance(
            environment.ToRef(), EnvironmentDesiredState.ForFoundation(version), environment.OwnerId, Author));

        foreach (var slot in version.Slots)
        {
            var desired = EnvironmentDesiredState.For(version, slot);

            var instance = new SlotInstance(
                environment.ToRef(), slot.Name, desired, environment.OwnerId, Author);

            // Read, not searched for: every slot resolves to the targets its version named, and shares the
            // environment's one landing zone inside them.
            instance.BindTargets(version.EffectiveTargetsFor(slot), Author);

            // Nothing observed: nothing is built, so the slot is pending until a provision builds it. Seeded as
            // present and healthy at neither level, it read Live and Healthy through every failed build of it — and
            // a release took it for somewhere to deploy before its cluster existed.
            context.SlotInstances.Add(instance);
        }
    }

    /// <summary>Capabilities the seeded production environments require of whatever hosts them.</summary>
    private const string HardenedRuntimeCapability = "hardened-runtime";
    private const string BackupEnabledCapability = "backup-enabled";

    // ── Name resolution ──

    private static TValue Resolve<TValue>(
        IReadOnlyDictionary<string, TValue> registry,
        string name,
        string kind) =>
        registry.TryGetValue(name, out var value)
            ? value
            : throw new InvalidOperationException(
                $"The sample data names the {kind} '{name}', which is not declared before it in "
                + $"{nameof(Northwind)}. Nothing was seeded.");

    private static void Register<TValue>(
        Dictionary<string, TValue> registry,
        string name,
        TValue value,
        string kind)
    {
        if (!registry.TryAdd(name, value))
        {
            throw new InvalidOperationException(
                $"The sample data declares the {kind} '{name}' twice. Names are unique per type, so the "
                + "second one would fail on the unique index at commit. Nothing was seeded.");
        }
    }
}
