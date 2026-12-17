using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Core.Infrastructure;
using Lembos.Core.Organization;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Persistence.Seeding;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Seeding;

/// <summary>
/// That the sample organization is data the domain will actually accept.
/// </summary>
/// <remarks>
/// The sample is written by hand, and almost every way of getting it wrong is invisible until something
/// tries to store it: a capability nested under another capability, a resource declared to consume an API,
/// a component pointed at a resource blueprint, a qualified name with an underscore in it. None of that is
/// caught by the compiler, and all of it throws from an aggregate constructor at service startup — where it
/// would take the Orchestrator down rather than merely leaving the catalog empty.
/// <para>
/// Run here rather than only in the integration suite because this needs no app host: SQLite enforces the
/// keys and the unique indexes, which is the other half of what could fail, and the whole sample seeds in
/// milliseconds. The integration test asks the different question of whether the deployed service actually
/// ran it.
/// </para>
/// </remarks>
[TestClass]
public class SampleDataSeederTests
{
    public TestContext TestContext { get; set; } = null!;

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Initialize()
    {
        _database = new OrchestratorDatabase();

        // Every seeded entity records the platform as its author, and CreatedById is a restricted foreign
        // key — so without this row the first insert fails, which is exactly what it is there to do.
        _database.Context.Principals.Add(
            ServiceAccount.CreatePlatform(PlatformPrincipal.Id, PlatformPrincipal.Name));
        _database.Context.SaveChanges();
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: an installation tried by real people sends the invitations. Left on the reserved domain, nobody could accept
    // one, and a group's notifications would be sent to a domain that refuses them.
    [TestMethod]
    public async Task TheSamplesAddresses_AreAtTheConfiguredDomain()
    {
        // Given
        const string domain = "try.example.com";

        // When
        await SeedAsync(emailDomain: domain);

        // Then
        await using var context = _database.NewContext();
        string[] expected = [.. Northwind.Users.Select(user => $"{user.Mailbox}@{domain}")];
        var people = await context.Users.AsNoTracking()
            .Where(user => expected.Contains(user.Email))
            .CountAsync(TestContext.CancellationToken);
        var groupAddresses = (await context.NotificationDestinations.AsNoTracking().ToListAsync(TestContext.CancellationToken))
            .Select(destination => destination.Address)
            .OfType<EmailAddress>()
            .Select(address => address.Email)
            .ToArray();

        Assert.AreEqual(Northwind.Users.Length, people);
        Assert.IsNotEmpty(groupAddresses);
        Assert.IsTrue(groupAddresses.All(address => address.EndsWith($"@{domain}", StringComparison.Ordinal)),
            string.Join(", ", groupAddresses));
    }

    // Why: the whole sample, through the real constructors and the real mapping. A count assertion looks
    // weak on its own, but reaching it means every aggregate accepted its arguments and every row satisfied
    // the schema — which is the failure this file exists to catch.
    [TestMethod]
    public async Task SeedsTheWholeSampleOrganization()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        Assert.AreEqual(Northwind.Groups.Length, await context.Groups.CountAsync(TestContext.CancellationToken));
        // Northwind's own people, not everyone in the table. The administrator is a platform principal the
        // essential seeder writes, and the sample now puts it in a group — so it is present and is not one
        // of them.
        Assert.AreEqual(Northwind.Users.Length, await SampleUsers(context).CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.Blueprints.Length, await context.Blueprints.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.AwsAccounts.Length, await context.ExecutionTargets.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.BusinessDomains.Length, await context.BusinessDomains.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.SoftwareSystems.Length, await context.SoftwareSystems.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.Apis.Length, await context.Apis.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.ResourcesOn(SampleDataConfig.Aws).Length, await context.Resources.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.Components.Length, await context.Components.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.EnvironmentsOn(SampleDataConfig.Aws).Length, await context.Environments.CountAsync(TestContext.CancellationToken));
    }

    // Why: a sample entity with no documentation shows an empty Docs tab, and one pointed at a folder with no page opens
    // on a failed read. Every one is pointed somewhere, and the platform area at Lembos's own documentation, whose
    // diagrams are the point of showing it.
    [TestMethod]
    public async Task EveryCatalogEntityAndBlueprint_NamesItsDocumentation_AndAsksForARead()
    {
        // Given / When
        await SeedAsync();

        // Then
        await using var context = _database.NewContext();
        var documentation = await context.Documentation.AsNoTracking().ToListAsync(TestContext.CancellationToken);
        var expected = Northwind.BusinessDomains.Length + Northwind.SoftwareSystems.Length + Northwind.Apis.Length
                       + Northwind.ResourcesOn(SampleDataConfig.Aws).Length + Northwind.Components.Length
                       + Northwind.Blueprints.Length;

        Assert.HasCount(expected, documentation);
        Assert.IsTrue(documentation.All(each => each.Source is not null && each.ReadRequestedAt is not null));

        var observability = await context.SoftwareSystems.AsNoTracking()
            .SingleAsync(system => system.Name.Name == "observability", TestContext.CancellationToken);
        var platform = documentation.Single(each => each.Subject.Id == observability.Id).Source!;
        Assert.AreEqual(SampleSources.LembosRepository, platform.Repository);
    }

    // Why: Azure modules are tried against the local emulator as AWS ones are, with nothing for a developer to set up; a
    // subscription seeded with no service principal, or a principal pointed anywhere else, would fail its first check.
    [TestMethod]
    public async Task OnAzure_BothSubscriptionTargets_AreSignedInToByTheEmulatorsDevelopmentApp_AtTheEmulator()
    {
        await SeedAsync(cloud: SampleDataConfig.Azure);

        await using var context = _database.NewContext();
        var subscriptions = (await context.ExecutionTargets
                .Where(target => target.Type == ExecutionTargetType.AzureSubscription)
                .ToListAsync(TestContext.CancellationToken))
            .Cast<AzureSubscriptionTarget>()
            .ToList();
        var principal = Assert.IsInstanceOfType<AzureServicePrincipalCredential>(await context.Credentials
            .SingleAsync(credential => credential.Id == subscriptions[0].Registered!.CredentialId, TestContext.CancellationToken));

        Assert.HasCount(Northwind.AzureSubscriptions.Length, subscriptions);
        Assert.IsTrue(subscriptions.All(target => target.Connection.SubscriptionId == Northwind.AzureEmulatorSubscription
                                                  && target.Connection.EmulatorUrl == principal.Identity.EmulatorUrl
                                                  && target.Registered!.CredentialId == principal.Id));
        Assert.IsNotNull(principal.Identity.EmulatorUrl);
        Assert.AreEqual(Northwind.AzureEmulatorApp, principal.Identity.ClientId);
        Assert.IsFalse(await context.ExecutionTargets.AnyAsync(
            target => target.Type == ExecutionTargetType.AwsAccount, TestContext.CancellationToken));
    }

    // Why: the sample is one cloud's at a time so a local run builds two environments, not a pair per cloud; and the
    // two clouds' samples are the same, so whatever is tried on one reads the same on the other.
    [TestMethod]
    [DataRow(SampleDataConfig.Aws)]
    [DataRow(SampleDataConfig.Azure)]
    public async Task EachCloud_IsSeededWithTheSameEnvironmentsAndResources_OnItsOwnModules(string cloud)
    {
        await SeedAsync(cloud: cloud);

        await using var context = _database.NewContext();
        var environments = await context.Environments.ToListAsync(TestContext.CancellationToken);
        var resources = await context.Resources.ToListAsync(TestContext.CancellationToken);

        CollectionAssert.AreEquivalent(
            new[] { $"{Northwind.Company}/sandbox", $"{Northwind.Company}/prod" },
            environments.Select(environment => environment.Name.ToString()).ToList());
        Assert.HasCount(2, resources);
        Assert.IsTrue(Northwind.ResourcesOn(cloud).All(resource => resource.Blueprint.StartsWith($"{cloud}/", StringComparison.Ordinal)));
    }

    // Why: a real subscription builds where it has room and on a version AKS still offers. Left at the emulator's
    // defaults, the landing zone would fail at its cluster, long after the sample was seeded.
    [TestMethod]
    public async Task TheAzureEnvironments_AreBuiltInTheConfiguredRegion_OnTheConfiguredVersion()
    {
        // When
        await SeedAsync(cloud: SampleDataConfig.Azure, azureLocation: "germanywestcentral", azureKubernetesVersion: "1.35",
            azureNodeVmSize: "Standard_D2s_v7");

        // Then
        await using var context = _database.NewContext();
        var environments = await context.Environments
            .Include(environment => environment.Versions)
            .ToListAsync(TestContext.CancellationToken);

        Assert.HasCount(2, environments);
        foreach (var environment in environments)
        {
            var inputs = environment.Versions.Single().InputValues;

            Assert.AreEqual(new LiteralExpression("\"germanywestcentral\""), inputs.Single(input => input.Name == "location").Expression);
            Assert.AreEqual(new LiteralExpression("\"1.35\""), inputs.Single(input => input.Name == "kubernetes_version").Expression);
            Assert.AreEqual(new LiteralExpression("\"Standard_D2s_v7\""), inputs.Single(input => input.Name == "node_vm_size").Expression);
        }
    }

    // Why: a service the sample deploys answers only at a host whose name reaches its environment's load balancer. Under
    // example.com nothing does, and no controller runs in the sample's clusters to fill the controller way's balancer.
    [TestMethod]
    public async Task TheAwsEnvironments_PublishUnderTheConfiguredDomain_InAutoMode()
    {
        // When
        await SeedAsync(ingressDomain: "dev.localhost");

        // Then
        await using var context = _database.NewContext();
        var environments = await context.Environments
            .Include(environment => environment.Versions)
            .ToListAsync(TestContext.CancellationToken);

        Assert.AreSequenceEqual(
            [("northwind/prod", "\"prod.northwind.dev.localhost\""), ("northwind/sandbox", "\"sandbox.northwind.dev.localhost\"")],
            [.. environments
                .OrderBy(environment => environment.Name.ToString(), StringComparer.Ordinal)
                .Select(environment => (environment.Name.ToString(),
                    ((LiteralExpression)environment.Versions.Single().InputValues.Single(input => input.Name == "ingress_domain").Expression).Json))]);
        Assert.IsTrue(environments.All(environment => environment.Versions.Single().InputValues
            .Single(input => input.Name == "load_balancing").Expression == new LiteralExpression("\"auto_mode\"")));
    }

    // Why: a service's url output carries the port its environment is reached on. Without it, the lab's addresses
    // pointed at port 80, where nothing on this machine answers.
    [TestMethod]
    public async Task TheEnvironments_SayThePortTheyAreReachedOn_WhereItIsNot80()
    {
        // When
        await SeedAsync(ingressPort: 4480);

        // Then
        await using var context = _database.NewContext();
        var environments = await context.Environments
            .Include(environment => environment.Versions)
            .ToListAsync(TestContext.CancellationToken);

        Assert.IsTrue(environments.All(environment => environment.Versions.Single().DeclaredOutputs
            .Single(output => output.Name == "ingressPortSuffix").Json == "\":4480\""));
    }

    [TestMethod]
    public void AnIngressDomain_IsADomain()
    {
        Assert.Contains(
            "SampleData:IngressDomain is 'localhost'",
            new SampleDataConfig { IngressDomain = "localhost" }.Validate().Single());
    }

    // Why: without a size of its own, an environment keeps the one its stage gives. Seeding a size anyway would pin every
    // emulated and real environment to one that a region may not offer.
    [TestMethod]
    public async Task TheAzureEnvironments_KeepTheirStagesSize_WhenNoneIsConfigured()
    {
        // When
        await SeedAsync(cloud: SampleDataConfig.Azure);

        // Then
        await using var context = _database.NewContext();
        var environments = await context.Environments
            .Include(environment => environment.Versions)
            .ToListAsync(TestContext.CancellationToken);

        Assert.IsTrue(environments.All(environment =>
            environment.Versions.Single().InputValues.All(input => input.Name != "node_vm_size")));
    }

    // Why: production's stage is more than a trial subscription may run in a region, so a published version would plan a
    // build that cannot be applied, and any release walking into it would fail at its queue after the sandbox stage.
    [TestMethod]
    public async Task OnAzure_ProductionIsADraft_AndNothingStandsOrIsPlacedThere()
    {
        // When
        await SeedAsync(cloud: SampleDataConfig.Azure);

        // Then
        await using var context = _database.NewContext();
        var environments = await context.Environments
            .Include(environment => environment.Versions)
            .ToListAsync(TestContext.CancellationToken);
        var production = environments.Single(environment => environment.Stage.IsProduction);
        var specs = await context.InstanceSpecs
            .Include(spec => spec.Versions)
            .ToListAsync(TestContext.CancellationToken);
        var foundations = await context.FoundationInstances.ToListAsync(TestContext.CancellationToken);

        Assert.AreEqual(VersionStatus.Draft, production.Versions.Single().Status);
        Assert.IsNull(production.EffectiveVersion);
        Assert.IsFalse(foundations.Any(foundation => foundation.EnvironmentRef.Id == production.Id));
        Assert.IsFalse(specs.SelectMany(spec => spec.Versions).Any(version =>
            version.Intent?.EntryFor(production.ToRef()) is not null));
    }

    // Why: the small class is a Burstable server, which a trial subscription was refused though Azure listed it, so the
    // ledger's first release on Azure would fail. Elsewhere the class follows the environment's tier as before.
    [TestMethod]
    [DataRow(SampleDataConfig.Azure, "\"medium\"")]
    [DataRow(SampleDataConfig.Aws, null)]
    public async Task TheLedger_AsksForTheMediumClass_OnAzureAlone(string cloud, string? expected)
    {
        // When
        await SeedAsync(cloud: cloud);

        // Then
        await using var context = _database.NewContext();
        var specs = await context.InstanceSpecs
            .Include(spec => spec.Versions).ThenInclude(version => version.InputValues)
            .Where(spec => spec.Type == InstanceSpecType.Resource)
            .ToListAsync(TestContext.CancellationToken);
        var resources = await context.Resources.ToListAsync(TestContext.CancellationToken);
        var ledger = resources.Single(resource => resource.Name.ToString() == "ordering/orders-db");
        var spec = specs.Single(candidate => candidate.SubjectRef.Id == ledger.Id);

        Assert.AreEqual(expected, spec.Versions.Single().InputValues
            .SingleOrDefault(input => input.Name == "size_class")?.Expression.ToString());
    }

    // Why: the defaults suit only the emulator, so a real subscription without its own region and version would seed
    // environments that cannot be built. Refused at startup, where the setting can be named.
    [TestMethod]
    [DataRow(null, null, false)]
    [DataRow("swedencentral", null, false)]
    [DataRow("swedencentral", "1.35", true)]
    public void ARealAzureSubscription_NeedsItsOwnRegionAndVersion(string? location, string? version, bool valid)
    {
        var config = new SampleDataConfig
        {
            Cloud = SampleDataConfig.Azure,
            AzureSubscriptionId = "11111111-1111-1111-1111-111111111111",
            AzureLocation = location,
            AzureKubernetesVersion = version
        };

        Assert.AreEqual(valid, !config.Validate().Any(), string.Join(" ", config.Validate()));
    }

    // Why: a resource module finds its environment's resource group, vault and outbound address by the names the
    // landing zone derives from its own name. Given the bare name instead, every resource fails at plan on a real
    // subscription, looking for a group that does not exist; the emulator never showed it.
    [TestMethod]
    public void EveryResourceModule_ReadsItsEnvironmentAsTheLandingZoneNamesItself()
    {
        string Reference(IEnumerable<InputDeclaration> inputs, string name) =>
            inputs.Single(input => input.Name == name).Bindings!.Single().Expression!.ToString();

        foreach (var cloud in Northwind.Clouds)
        {
            var landingZone = Northwind.Blueprints.Single(blueprint =>
                blueprint.Type == BlueprintType.Environment && blueprint.Name.StartsWith($"{cloud}/", StringComparison.Ordinal));
            var named = Reference(BlueprintContracts.InputsFor(landingZone.Name), "name");

            foreach (var resource in Northwind.ResourcesOn(cloud))
                Assert.AreEqual(named, Reference(BlueprintContracts.InputsFor(resource.Blueprint), "environment"), resource.Blueprint);
        }
    }

    // Why: the emulator's AKS cluster has no Entra sign-in. Generated with the Entra exchange, every slot's target would
    // be refused a token at its first rollout; the admin credential is what the emulator gives.
    [TestMethod]
    public async Task TheAzureEnvironments_OnTheEmulator_ReachTheirSlotsWithTheClustersAdminCredential()
    {
        await SeedAsync(cloud: SampleDataConfig.Azure);

        var generation = await AzureGenerationAsync();

        Assert.AreEqual(CredentialMethod.AksAdminCredentialExchange, generation.Method);
    }

    // Why: a real subscription's cluster signs the platform in with Entra and has no local accounts to give an admin
    // credential for. The sample keeps no secret for it: it is reached as the platform's own managed identity.
    [TestMethod]
    public async Task TheAzureEnvironments_OnARealSubscription_ReachTheirSlotsWithAnEntraToken_AsTheManagedIdentity()
    {
        const string subscription = "8f2c1c9a-0d4e-4d1b-9a55-4b3a2a7d6e10";

        await SeedAsync(cloud: SampleDataConfig.Azure, azureSubscriptionId: subscription);

        await using var context = _database.NewContext();
        var targets = (await context.ExecutionTargets
                .Where(candidate => candidate.Type == ExecutionTargetType.AzureSubscription)
                .ToListAsync(TestContext.CancellationToken))
            .Cast<AzureSubscriptionTarget>()
            .ToList();
        Assert.IsTrue(targets.All(target => target.Connection.SubscriptionId == subscription && target.Connection.EmulatorUrl is null));
        Assert.IsInstanceOfType<AzureAmbientCredential>(await context.Credentials
            .SingleAsync(credential => credential.Id == targets[0].Registered!.CredentialId, TestContext.CancellationToken));

        var generation = await AzureGenerationAsync();
        Assert.AreEqual(CredentialMethod.AksEntraTokenExchange, generation.Method);
    }

    private async Task<TargetGeneration> AzureGenerationAsync()
    {
        await using var context = _database.NewContext();
        var azure = (await context.Environments
                .Include(environment => environment.Versions)
                .ToListAsync(TestContext.CancellationToken))
            .Single(environment => environment.Name.ToString() == $"{Northwind.Company}/sandbox");
        var version = await new BlueprintRepository(context).GetVersionByIdAsync<EnvironmentBlueprintVersion>(
            azure.EffectiveVersion!.BlueprintVersionRef.Id, TestContext.CancellationToken);

        return version!.GeneratesTargets.Single();
    }

    // Why: a landing zone is built in the region its provider block is given, which is the one its account's entry pins;
    // with none pinned, the block falls back to us-east-1, and the sample's environments would be built there.
    [TestMethod]
    public async Task EverySampleEnvironment_PinsItsAccountToTheRegionItsLandingZoneIsBuiltIn()
    {
        await SeedAsync();

        await using var context = _database.NewContext();
        var environments = await context.Environments
            .Include(environment => environment.Versions)
            .ToListAsync(TestContext.CancellationToken);

        foreach (var environment in environments)
        {
            Assert.AreEqual(Northwind.HomeRegion, environment.EffectiveVersion!.Targets.Single().Region, environment.Name.ToString());
        }
    }

    // Why: Floci 2.x refuses a cluster token signed with its deployer key, whose secret is public, so accounts reached
    // with it could build a landing zone and then make no namespace on its cluster. Reached as the app host's role, both
    // accounts sign in with a secret the emulator issued, and nothing secret is seeded.
    [TestMethod]
    public async Task GivenTheAppHostsRole_BothAwsAccountsAreReachedAsIt_AtTheEmulator()
    {
        // Given
        const string role = "arn:aws:iam::000000000000:role/lembos-sample";

        // When
        await SeedAsync(emulatorRoleArn: role);

        // Then
        await using var context = _database.NewContext();
        var assumed = Assert.IsInstanceOfType<AwsRoleCredential>(await context.Credentials
            .SingleAsync(credential => credential.Name.Name == "floci", TestContext.CancellationToken));
        var accounts = await context.ExecutionTargets
            .Where(target => target.Type == ExecutionTargetType.AwsAccount)
            .ToListAsync(TestContext.CancellationToken);

        Assert.AreEqual(role, assumed.Identity.RoleArn);
        Assert.IsNotNull(assumed.Identity.EmulatorUrl);
        Assert.IsNull(Assert.IsInstanceOfType<PortalOrigin>(assumed.Origin).Secret);
        Assert.HasCount(Northwind.AwsAccounts.Length, accounts);
        Assert.IsTrue(accounts.All(account => account.Registered!.CredentialId == assumed.Id));
    }

    // Why: an account the emulator's address is written on is reached only there, so a real account given that address
    // was never reached at all, and its environments were built nowhere. A real account names none, and is reached at
    // AWS's own endpoints as the role it is given; a state bucket's name is unique across AWS, so it carries the account.
    [TestMethod]
    public async Task OnARealAwsAccount_BothAccountsNameIt_AtAwsOwnEndpoints_AsTheConfiguredRole()
    {
        // Given
        const string account = "123456789012";
        const string role = "arn:aws:iam::123456789012:role/lembos-sample";

        // When
        await SeedAsync(awsAccountId: account, awsRoleArn: role);

        // Then
        await using var context = _database.NewContext();
        var assumed = Assert.IsInstanceOfType<AwsRoleCredential>(await context.Credentials
            .SingleAsync(credential => credential.Name.Name == "aws-role", TestContext.CancellationToken));
        var accounts = (await context.ExecutionTargets
                .Where(target => target.Type == ExecutionTargetType.AwsAccount)
                .ToListAsync(TestContext.CancellationToken))
            .Cast<AwsAccountTarget>()
            .ToList();

        Assert.AreEqual(role, assumed.Identity.RoleArn);
        Assert.IsNull(assumed.Identity.EmulatorUrl);
        Assert.IsFalse(await context.Credentials.AnyAsync(
            credential => credential.Name.Name == "floci", TestContext.CancellationToken));
        Assert.HasCount(Northwind.AwsAccounts.Length, accounts);
        foreach (var target in accounts)
        {
            var connection = (AwsAccountConnection)target.Connection;
            Assert.AreEqual(account, connection.AccountId, target.Name.ToString());
            Assert.IsNull(connection.EmulatorUrl, target.Name.ToString());
            Assert.IsFalse(connection.UsePathStyle, target.Name.ToString());
            Assert.AreEqual(assumed.Id, target.Registered!.CredentialId, target.Name.ToString());
            Assert.AreEqual($"lembos-tfstate-{account}-{target.Name.Name}", target.StateBucket!.BucketName, target.Name.ToString());
        }
    }

    // Why: with no role given, a real account is reached as each pod's own identity, which holds nothing; seeding the
    // emulator's key there would hand a real account a public secret.
    [TestMethod]
    public async Task OnARealAwsAccount_WithNoRole_ItIsReachedAsThePodsOwnIdentity()
    {
        // When
        await SeedAsync(awsAccountId: "123456789012");

        // Then
        await using var context = _database.NewContext();
        var ambient = Assert.IsInstanceOfType<AwsAmbientCredential>(await context.Credentials
            .SingleAsync(credential => credential.Name.Name == "aws-workload-identity", TestContext.CancellationToken));
        var accounts = await context.ExecutionTargets
            .Where(target => target.Type == ExecutionTargetType.AwsAccount)
            .ToListAsync(TestContext.CancellationToken);

        Assert.IsNull(ambient.Identity.EmulatorUrl);
        Assert.IsTrue(accounts.All(target => target.Registered!.CredentialId == ambient.Id));
    }

    // Why: the seeder would refuse a malformed id or ARN only inside its transaction, which then seeds nothing.
    [TestMethod]
    [DataRow("123456789012", null, true)]
    [DataRow("123456789012", "arn:aws:iam::123456789012:role/lembos-sample", true)]
    [DataRow("12345", null, false)]
    [DataRow("123456789012", "lembos-sample", false)]
    public void ARealAwsAccount_IsTwelveDigits_AndItsRoleAnArn(string account, string? role, bool valid)
    {
        var config = new SampleDataConfig { AwsAccountId = account, AwsRoleArn = role };

        Assert.AreEqual(valid, !config.Validate().Any(), string.Join(" ", config.Validate()));
    }

    // Why: what MailPit is for the sample's mail. A fresh sample with nothing pointed at the local catcher has a webhook
    // feature with nothing to show, and a developer has to stand a receiver up before seeing one signed event.
    [TestMethod]
    public async Task TheRootGroupsWebhook_PostsEverythingBeneathItToTheCatcher_AndAsksToBeConnected()
    {
        // Given
        const string session = "https://webhooks.dev.localhost:8433/4e6f7274-6877-4964-a000-776562686f6f";

        // When
        await SeedAsync(webhookTesterUrl: session);

        // Then
        await using var context = _database.NewContext();
        var root = await context.Groups.SingleAsync(group => group.Name == Northwind.RootGroup, TestContext.CancellationToken);
        var webhook = await context.Webhooks.SingleAsync(TestContext.CancellationToken);
        var key = await context.Credentials.SingleAsync(credential => credential.Id == webhook.SigningKeyId, TestContext.CancellationToken);

        Assert.AreEqual(root.Id, webhook.OwnerId);
        Assert.AreEqual(session, webhook.Url);
        Assert.IsTrue(webhook.IncludeSubgroups);
        Assert.AreSequenceEqual(
            [.. WebhookEventTypes.Subscribable.Select(type => type.Name)], [.. webhook.EventTypes], SequenceOrder.InAnyOrder);
        Assert.AreEqual(root.Id, key.OwnerId);
        Assert.IsTrue(await context.AuditLog.AnyAsync(
            entry => entry.EntityId == webhook.Id && entry.EventName == "webhook-verification-requested", TestContext.CancellationToken));
    }

    // Why: the catcher exists only where the app host runs it. A sample anywhere else pointed at it would fail its test
    // event and sit unconnected on the root group's page.
    [TestMethod]
    public async Task WithNoCatcher_NoWebhookIsSeeded()
    {
        await SeedAsync();

        await using var context = _database.NewContext();
        Assert.IsFalse(await context.Webhooks.AnyAsync(TestContext.CancellationToken));
    }

    // Why: the sample is where configuration is shown as what it is — the spec's values, layered. Production moving
    // one setting must merge over Common, not replace it: a map overridden whole would drop every setting the layer
    // did not repeat, and the cart would run in production without its basket lifetime.
    [TestMethod]
    public async Task TheCartsProductionSettings_MergeOverCommon()
    {
        await SeedAsync();

        await using var context = _database.NewContext();
        var cart = await context.Components.SingleAsync(
            component => component.Name.Name == "cart-service", TestContext.CancellationToken);
        var spec = (await context.InstanceSpecs
                .Include(candidate => candidate.Versions).ThenInclude(version => version.InputValues)
                .ToListAsync(TestContext.CancellationToken))
            .Single(candidate => candidate.SubjectRef.Id == cart.Id);
        var version = spec.EffectiveVersion!;
        var production = (await context.Environments.ToListAsync(TestContext.CancellationToken))
            .Single(environment => environment.Stage.IsProduction && version.Intent!.EntryFor(environment.ToRef()) is not null);

        // Production's entry stands on its own, placed over Common's map where the values resolve.
        var values = version.ValuesFor(production.ToRef());

        Assert.AreEqual(new LiteralExpression("\"warn\""), values.Single(value => value.Name == "config.LOG_LEVEL").Expression);
        Assert.AreEqual("30", Domain.Aggregates.Delivery.InstanceSpecs.InputLayering.WrittenAt(values, "config.CART_TTL_MINUTES")?.GetValue<string>());
    }

    // Why: **without a build, the whole delivery half of the platform is unreachable from a fresh
    // install.** A component placement must pin an artifact and a rollout must name one, so an empty
    // Artifacts table means nothing can be placed and nothing can be deployed — and the sample has no CI
    // to produce one.
    [TestMethod]
    public async Task EveryComponentWithASpecHasABuildOfItsOwn()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var artifacts = await context.Artifacts.ToListAsync(TestContext.CancellationToken);
        var specs = await context.InstanceSpecs
            .Where(spec => spec.Type == InstanceSpecType.Component)
            .ToListAsync(TestContext.CancellationToken);

        // A component with a spec and no build is one nothing can release — the chain broke on that before.
        foreach (var spec in specs)
            Assert.Contains(artifact => artifact.ComponentRef.Id == spec.SubjectRef.Id, artifacts, "A component with a spec has no build.");

        // A repository per component: Artifacts is unique on (Repository, Digest), and an archetype's bytes are one
        // digest, so they can stand once in each component's repository and never twice in one.
        Assert.HasCount(
            artifacts.Count, artifacts.Select(artifact => artifact.Repository).Distinct(StringComparer.Ordinal),
            "Two builds share a repository.");

        foreach (var artifact in artifacts)
        {
            Assert.IsTrue(artifact.IsDeployable, $"'{artifact.Repository}' is not deployable.");

            // The digest is the artifact's identity and the field a chart pins over its tag, so a wrong
            // one is a rollout that renders perfectly and then cannot pull.
            Assert.StartsWith("sha256:", artifact.Digest);
            Assert.AreEqual(71, artifact.Digest.Length, $"'{artifact.Digest}' is not a sha256 digest.");

            Assert.StartsWith("ghcr.io/lembosproj/northwind/apps/", artifact.Repository);
            Assert.AreEqual(SampleSources.AppsVersion, artifact.Tag);
        }
    }

    // Why: provenance is what supply-chain policy reads. Seeding a signature nobody produced would hand
    // PolicyFact.ArtifactIsSigned a fact that is false — the one thing a guardrail must never be given.
    // The signed-artifact guardrail refusing these is the guardrail working.
    [TestMethod]
    public async Task TheSeededBuilds_CarryTheirRealProvenance_AndClaimNoSignature()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        foreach (var artifact in await context.Artifacts.ToListAsync(TestContext.CancellationToken))
        {
            Assert.AreEqual(SampleSources.AppsCommit, artifact.Provenance.SourceCommit);
            Assert.AreEqual(SampleSources.Repository, artifact.Provenance.SourceRepository);
            Assert.IsFalse(artifact.Provenance.IsSigned, "A build claims a signature nobody produced.");
            Assert.IsFalse(artifact.Provenance.HasSbom, "A build claims an SBOM nobody produced.");
        }
    }

    // Why: a build belongs to the component it was built from, and `deployableArtifacts` filters on that. Each holds
    // its archetype's bytes, so one of the wrong archetype would offer a chart an image it cannot run.
    [TestMethod]
    public async Task EachBuildBelongsToAComponentOfItsOwnArchetype()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var components = await context.Components.ToDictionaryAsync(
            component => component.Id, TestContext.CancellationToken);

        foreach (var artifact in await context.Artifacts.ToListAsync(TestContext.CancellationToken))
        {
            var component = components[artifact.ComponentRef.Id];

            var declared = Northwind.Components.Single(candidate =>
                candidate.Name == component.Name.ToString());

            Assert.AreEqual(
                SampleSources.ArchetypeDigest(declared.Blueprint),
                artifact.Digest,
                $"'{declared.Name}' carries a build of another archetype.");
        }
    }

    // Why: permission is not reach. The administrator holds every permission there is and is seeded into no
    // group, and ownership is a second layer — so the one account a fresh installation can sign in as could
    // read the whole environment page and be refused when it pressed Provision, with a message about
    // ownership, on a platform where it owns everything by permission.
    //
    // The membership must also not reach Identity: that account is seeded on both sides, and mirroring its
    // groups would strip the Administrator role Identity gives it. WorkflowTriggerMap skips the platform's
    // own principals for exactly that reason, and this asserts it still does.
    [TestMethod]
    public async Task TheAdministratorIsInTheRootGroupAndTheSquadThatOwnsThePlatformsOwnThings()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var memberships = await context.Groups.AsNoTracking()
            .Include(group => group.Members)
            .Where(group => group.Name == Northwind.RootGroup || group.Name == Northwind.PlatformSquad)
            .ToDictionaryAsync(group => group.Name, TestContext.CancellationToken);

        Assert.Contains(
            member => member.Id == GlobalAdminUser.Id, memberships[Northwind.RootGroup].Members,
            $"The administrator is not in {Northwind.RootGroup}, so a product team's things refuse the only "
            + "account a fresh installation can sign in as.");

        Assert.Contains(
            member => member.Id == GlobalAdminUser.Id, memberships[Northwind.PlatformSquad].Members,
            $"The administrator is not in {Northwind.PlatformSquad}, so every command that checks reach "
            + "against it refuses the only account a fresh installation can sign in as.");

        var triggers = await context.WorkflowTriggers.AsNoTracking()
            .Where(trigger => trigger.PartitionKey == $"user-{GlobalAdminUser.Id}")
            .ToListAsync(TestContext.CancellationToken);

        Assert.IsEmpty(
            triggers,
            "Adding the administrator to a group asked Identity to mirror its membership, which strips the "
            + "Administrator role Identity seeds it with.");
    }

    // Why: a sample seeder that threw because an essential principal was missing would be a startup failure
    // about the wrong thing. Both attachments above are skipped instead — but skipping silently is how they
    // would disappear if the two seeders were ever reordered, so the skip is stated rather than assumed.
    [TestMethod]
    public async Task WithNoPlatformPrincipalsSeededYet_TheRestOfTheSampleStillLands()
    {
        await SeedAsync(withPlatformPrincipals: false);

        await using var context = _database.NewContext();

        Assert.AreEqual(
            Northwind.EnvironmentsOn(SampleDataConfig.Aws).Length,
            await context.Environments.CountAsync(TestContext.CancellationToken));
    }

    // Why: publishing a version is what asks the platform to plan every slot it declares, and a seeded
    // organisation whose environments were published without that would be environments that look
    // configured and have never worked out what they would build.
    //
    // A plan and nothing more, which is what makes this safe to do on every fresh database: nothing is applied until
    // somebody approves it.
    //
    // One trigger per environment rather than per slot: its provision builds the foundation and then every slot on it,
    // so production's two slots share the environment's row (ADR012).
    [TestMethod]
    public async Task SeedingAsksForAPlanOfEveryEnvironment()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var triggers = await context.WorkflowTriggers.AsNoTracking()
            .Where(trigger => trigger.WorkflowType == PlatformWorkflows.ProvisionEnvironmentVersion)
            .ToListAsync(TestContext.CancellationToken);

        Assert.HasCount(Northwind.EnvironmentsOn(SampleDataConfig.Aws).Length, triggers);

        var environments = await context.Environments.AsNoTracking()
            .Select(environment => environment.Id)
            .ToListAsync(TestContext.CancellationToken);

        foreach (var environmentId in environments)
        {
            Assert.Contains(
                trigger => trigger.PartitionKey == $"environment-{environmentId}", triggers,
                $"Environment {environmentId} was published without anything asking what it would build.");
        }
    }

    // Why: the sample's people have to reach Identity, and for a long time they did not. They were seeded
    // Active so the organization would not render as half-onboarded, and provisioning — the only thing that
    // creates a sign-in account — declines anybody who is not Invited, because everyone else who arrives
    // Active got their identifier from Identity in the first place. Nothing failed: the triggers were written
    // and the workflows ran and returned "nothing to do".
    //
    // So this asserts the status and the trigger together. Either alone is satisfied by the broken version.
    [TestMethod]
    public async Task EverySampleUserIsInvitedAndHasProvisioningOwed()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var users = await SampleUsers(context).ToListAsync(TestContext.CancellationToken);
        var triggers = await context.WorkflowTriggers.AsNoTracking().ToListAsync(TestContext.CancellationToken);

        Assert.IsTrue(
            users.TrueForAll(user => user.Status == PrincipalStatus.Invited),
            "A sample user who is already Active is one that provisioning will decline to give an account.");

        foreach (var user in users)
        {
            Assert.Contains(
                trigger =>
                    trigger.WorkflowType == PlatformWorkflows.UserProvisioning
                    && trigger.PartitionKey == $"user-{user.Id}", triggers,
                $"{user.Email} was seeded without a provisioning trigger, so no account is ever created.");
        }

        // The identifier the trigger names is the one the row is stored under. Entity mints nothing, so a
        // user built without an explicit id would carry Guid.Empty into UserCreatedDomainEvent — and the
        // partition assertion above would pass while naming a person who does not exist.
        Assert.IsFalse(
            users.Exists(user => user.Id == Guid.Empty),
            "A seeded user with an empty id would provision an account under the wrong identifier.");
    }

    // Why: an invitation without a role is accepted, signed in and refused everything. Nothing fails on the
    // way there — provisioning pushes whatever roles the person holds, and none is a valid set to push.
    [TestMethod]
    public async Task EverySampleUserIsInvitedWithTheirRole()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var users = await SampleUsers(context)
            .Include(user => user.Roles)
            .ToListAsync(TestContext.CancellationToken);

        Assert.HasCount(Northwind.Users.Length, users);

        foreach (var declared in Northwind.Users)
        {
            var user = users.Single(user => user.Name == declared.Name);

            Assert.Contains(
                role => role.Name == declared.Role, user.Roles,
                $"{user.Email} was invited without the {declared.Role} role, so they sign in without its permissions.");
        }
    }

    // Why: a Maintainer approves and promotes in the groups they reach. In her squad alone, Aisha Bello would reach
    // only the Runtime Squad's things, and the other squads' releases would wait for the bootstrap administrator.
    [TestMethod]
    public async Task TheSamplesMaintainer_IsInTheRootGroup_SoSheReachesEveryTeam()
    {
        // When
        await SeedAsync();

        // Then
        await using var context = _database.NewContext();
        var maintainer = Northwind.Users.Single(user => user.Role == BuiltInRoles.MaintainerName);
        var groups = await context.Groups.AsNoTracking()
            .Include(group => group.Members)
            .ToListAsync(TestContext.CancellationToken);
        var user = await SampleUsers(context).SingleAsync(user => user.Name == maintainer.Name, TestContext.CancellationToken);

        Assert.AreEqual(Northwind.RootGroup, maintainer.AlsoIn);
        foreach (var name in new[] { maintainer.Group, Northwind.RootGroup })
        {
            Assert.Contains(member => member.Id == user.Id, groups.Single(group => group.Name == name).Members,
                $"{maintainer.Name} is not a member of {name}.");
        }
    }

    // Why: the sample exists to show hierarchy, and a flat sample would still pass every count above. This
    // asserts the tree is actually a tree — with a root layer, a nested layer, and the ladder's rule holding
    // at every edge.
    [TestMethod]
    public async Task TheBusinessDomainHierarchyIsTwoRealLevels()
    {
        await SeedAsync();

        await using var context = _database.NewContext();
        var domains = await context.BusinessDomains.ToListAsync(TestContext.CancellationToken);
        var byId = domains.ToDictionary(domain => domain.Id);

        var areas = domains.Where(domain => domain.Type == BusinessDomainType.BusinessArea).ToList();
        var capabilities = domains.Where(domain => domain.Type == BusinessDomainType.Capability).ToList();

        Assert.IsGreaterThanOrEqualTo(2, areas.Count, "A sample with one business area does not show breadth.");
        Assert.IsGreaterThan(areas.Count, capabilities.Count,
            "Capabilities should outnumber areas, or the second level is decoration.");

        // The rule the type ladder encodes: a business area is a root, and a capability hangs off one.
        Assert.IsTrue(areas.TrueForAll(area => area.ParentBusinessDomainId is null));

        foreach (var capability in capabilities)
        {
            Assert.IsNotNull(capability.ParentBusinessDomainId,
                $"Capability '{capability.Name}' has no parent, so it sits at the same level as a business area.");

            Assert.AreEqual(
                BusinessDomainType.BusinessArea,
                byId[capability.ParentBusinessDomainId!.Value].Type,
                $"Capability '{capability.Name}' is nested under something that is not a business area.");
        }

        // An area owns more than one capability, so the tree is not a spine.
        var branching = areas.Count(area =>
            capabilities.Count(capability => capability.ParentBusinessDomainId == area.Id) > 1);

        Assert.IsGreaterThanOrEqualTo(1, branching, "A business area should hold several capabilities.");
    }

    // Why: the graph is the reason a catalog is worth having, and it is the part most likely to be quietly
    // wrong — a dependency naming something that was never declared resolves to nothing and the component
    // simply depends on less than it says.
    [TestMethod]
    public async Task EveryDeclaredDependencyResolvedToSomethingThatExists()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var components = await context.Components.ToListAsync(TestContext.CancellationToken);
        var known = new HashSet<Guid>(
            (await context.Apis.Select(api => api.Id).ToListAsync(TestContext.CancellationToken))
            .Concat(await context.Resources.Select(resource => resource.Id).ToListAsync(TestContext.CancellationToken))
            .Concat(components.Select(component => component.Id)));

        var declared = Northwind.Components.ToDictionary(component => component.Name);

        foreach (var component in components)
        {
            var expected = declared[component.Name.ToString()];

            Assert.HasCount(
                expected.Provides.Length + expected.Consumes.Length + expected.DependsOn.Length,
                component.Dependencies,
                $"'{component.Name}' stored a different number of edges than it declared.");

            foreach (var dependency in component.Dependencies)
            {
                Assert.Contains(
                    dependency.Target.Id, known,
                    $"'{component.Name}' depends on {dependency.Target}, which is not in the catalog.");
            }
        }
    }

    // Why: fan-in is the thing a catalog answers that a repository listing cannot — "who breaks if I change
    // this". A sample where every system only talks to itself would render a graph with no edges worth
    // drawing, and would still pass every assertion above.
    [TestMethod]
    public async Task TheGraphHasCrossSystemFanIn()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var components = await context.Components.ToListAsync(TestContext.CancellationToken);
        var apis = await context.Apis.ToDictionaryAsync(api => api.Id, TestContext.CancellationToken);

        var consumersPerApi = components
            .SelectMany(component => component.ConsumedApis
                .Select(dependency => (ApiId: dependency.Target.Id, component.SoftwareSystemId)))
            .GroupBy(edge => edge.ApiId)
            .ToList();

        var mostConsumed = consumersPerApi
            .OrderByDescending(group => group.Select(edge => edge.SoftwareSystemId).Distinct().Count())
            .First();

        Assert.IsGreaterThanOrEqualTo(
            2, mostConsumed.Select(edge => edge.SoftwareSystemId).Distinct().Count(),
            $"The most-consumed API ('{apis[mostConsumed.Key].Name}') is consumed from one software system, so "
            + "the sample shows no fan-in.");
    }

    // Why: a published blueprint version whose artifact has never been probed is excluded from
    // LatestRunnable, which is what an environment resolves through. Without the availability the
    // seeder records, the sample would have blueprints that resolve to nothing.
    [TestMethod]
    public async Task EveryBlueprintHasARunnableVersion()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var blueprints = await context.Blueprints
            .Include(blueprint => blueprint.Versions)
            .ToListAsync(TestContext.CancellationToken);

        foreach (var blueprint in blueprints)
        {
            Assert.IsNotNull(
                blueprint.LatestRunnable,
                $"Blueprint '{blueprint.Name}' has no runnable version, so nothing can be built from it.");
        }
    }

    // Why: a version's digest is what the worker compares the registry against before it runs anything, and each
    // version is a push of its own. Two fetchable versions sharing one pin means one of them was copied rather than
    // read from the registry — and the copy is the version that reports DigestMismatch the first time it is checked.
    [TestMethod]
    public async Task EverySeededVersion_PinsItsOwnPackageInTheSamplesRegistry()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var versions = (await context.Blueprints
                .Include(blueprint => blueprint.Versions)
                .ToListAsync(TestContext.CancellationToken))
            .SelectMany(blueprint => blueprint.Versions)
            .ToList();

        var sources = versions
            .Select(version => version.Tool.Source!)
            .Concat(versions.Select(version => version.ToolAt(EnvironmentLevel.Slot)?.Source).OfType<BlueprintArtifactSource>())
            .ToList();

        foreach (var source in sources)
        {
            var package = Assert.IsInstanceOfType<OciSource>(source, $"'{source}' is not a registry package.");
            Assert.StartsWith("oci://ghcr.io/lembosproj/northwind/", package.Registry);
            Assert.IsFalse(package.Package.StartsWith("helm-", StringComparison.Ordinal), $"'{source}' names its tool.");
            Assert.IsNull(source.Path, $"'{source}' looks inside a package that holds one chart or module.");
            Assert.AreEqual(71, source.Digest?.Length, $"'{source}' does not pin a sha256 digest.");
        }

        var fetchable = versions
            .Where(version => version.AvailabilityStatus != BlueprintVersionAvailability.NotFound)
            .Select(version => version.Tool.Source!.Digest)
            .ToList();

        Assert.HasCount(fetchable.Count, fetchable.Distinct(StringComparer.Ordinal), "Two versions pin one push.");
    }

    // Why: a ComponentSpec is the developer's half of delivery, and until it is seeded the Portal's spec tab
    // renders "nothing declared" for every component in the sample — a tab that is reachable, correct, and
    // demonstrates none of what it is for. The gap is seeded too: intent is something somebody writes down,
    // so the components nobody would have written one for do not have one, and that is the only way the
    // empty state is reachable at all.
    [TestMethod]
    public async Task ComponentsThatAreRealCarryASpecAndTheRestDoNot()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var specs = await context.InstanceSpecs
            .Include(spec => spec.Versions).ThenInclude(version => version.InputValues)
            .Where(spec => spec.Type == InstanceSpecType.Component)
            .ToListAsync(TestContext.CancellationToken);

        var expected = Northwind.Components
            .Where(component =>
                component.Lifecycle == LifecycleStage.Production || component.Lifecycle == LifecycleStage.Beta)
            .ToList();

        Assert.HasCount(expected.Count, specs);

        Assert.IsLessThan(
            Northwind.Components.Length, expected.Count,
            "Every component carries a spec, so the Portal's 'no spec declared' state is unreachable from "
            + "the sample and the action that resolves it cannot be exercised.");

        // Every spec has something in force. A spec whose only version is a draft is a legitimate state and
        // a deliberately awkward one to seed everywhere: it would leave the tab's effective-version cards
        // empty for the whole sample.
        foreach (var spec in specs)
        {
            Assert.IsNotNull(
                spec.EffectiveVersion,
                "A seeded spec has no effective version, so the component declares nothing in force.");
        }
    }

    // Why: a resource's provisioning is decided by its spec (ADR005), so applying it and tearing it down are
    // reachable from the sample — for each resource something depends on, so what reads it has outputs to read once
    // it is built. Retention lets each be taken away, with a grace that keeps a mistake cancellable. Drafts:
    // publishing one is what cuts its first release (ADR015), which a published seed would race at startup.
    [TestMethod]
    public async Task EveryResourceSpecIsADraftThatPlacesIt_AndLetsItBeTakenAway()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var specs = await context.InstanceSpecs
            .Include(candidate => candidate.Versions)
            .Where(candidate => candidate.Type == InstanceSpecType.Resource)
            .ToListAsync(TestContext.CancellationToken);

        Assert.HasCount(Northwind.ResourcesOn(SampleDataConfig.Aws).Length, specs, "A resource something depends on has no spec to provision it.");

        foreach (var spec in specs)
        {
            var version = spec.Versions.Single();

            Assert.IsNull(spec.EffectiveVersion);
            Assert.IsNotNull(version.Intent);
            Assert.IsFalse(version.Retention!.DeletionProtected);
            Assert.IsNotNull(version.Retention.OrphanGrace);
        }
    }

    // Why: the sample is where dependencies are seen working, so every edge a component with a spec declares is read
    // by that spec — a resource as a binding, a web service it calls as an upstream. An edge its spec ignored would be
    // a dependency the catalogue draws and the workload never receives.
    [TestMethod]
    public async Task EverySpecReadsWhatItsComponentDependsOn()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var components = await context.Components.ToListAsync(TestContext.CancellationToken);
        var specs = await context.InstanceSpecs
            .Include(candidate => candidate.Versions).ThenInclude(version => version.InputValues)
            .Where(candidate => candidate.Type == InstanceSpecType.Component)
            .ToListAsync(TestContext.CancellationToken);

        foreach (var spec in specs)
        {
            var component = components.Single(candidate => candidate.Id == spec.SubjectRef.Id);
            var read = spec.EffectiveVersion!.InputValues
                .SelectMany(value => value.Expression.Reads)
                .OfType<DependencyReference>()
                .Select(reference => reference.Entry.Id)
                .ToHashSet();

            foreach (var dependency in component.DependsOn)
                Assert.Contains(dependency.Target.Id, read, $"{component.Name}'s spec reads nothing of {dependency.Target}.");
        }

        var bff = specs.Single(spec => spec.SubjectRef.Id == components.Single(component => component.Name.ToString() == "checkout/checkout-bff").Id);

        Assert.IsNotNull(bff.EffectiveVersion!.FindValue("upstreams.orderApi"), "The checkout backend does not call the order service.");
        Assert.IsNotNull(bff.EffectiveVersion.FindValue("resourceBindings.checkoutSessionCache.secretRef"));
    }

    // Why: the version table on the spec tab offers a different action per status, and a sample where every
    // version is Published exercises exactly one of them. One component carries the history that makes the
    // other two reachable — and it is the same ordering trap as the blueprint one: a deprecated version is
    // still resolvable, so it competes for EffectiveVersion and wins on a tie.
    [TestMethod]
    public async Task OneComponentSpecCarriesAHistoryAndItsNewestVersionIsTheEffectiveOne()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var specs = await context.InstanceSpecs
            .Include(spec => spec.Versions).ThenInclude(version => version.InputValues)
            .ToListAsync(TestContext.CancellationToken);

        var withHistory = specs.Where(spec => spec.Versions.Count > 1).ToList();

        Assert.HasCount(1, withHistory,
            "Exactly one spec should carry a history: none leaves the draft and deprecated rows unreachable, "
            + "and several would make the ordinary case look like the exception.");

        var statuses = withHistory[0].Versions
            .ToDictionary(version => version.VersionTag, version => version.Status);

        Assert.AreEqual(VersionStatus.Deprecated, statuses["1.0.0"]);
        Assert.AreEqual(VersionStatus.Published, statuses["1.1.0"]);
        Assert.AreEqual(VersionStatus.Draft, statuses["2.0.0-rc.1"]);

        Assert.AreEqual("1.1.0", withHistory[0].EffectiveVersion?.VersionTag);
    }

    // Why: <b>ResourceNeed is gone</b> — a blueprint's inputs plus a dependency reference authorised by
    // CatalogDependency say the same thing, and the need was a second place to say it. What has to stay
    // true is that the catalogue edge and the spec's supplied values agree: a sample seeding specs that
    // declare nothing would render empty cards and teach the reader that a spec is a formality.
    [TestMethod]
    public async Task ASpecAndItsCatalogueEdgesAgreeAboutWhatTheComponentRunsOn()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        // Dependencies need no Include: they are a serialised column on the component row.
        var component = await context.Components.SingleAsync(
            candidate => candidate.Name.Namespace == "ordering" && candidate.Name.Name == "order-api",
            TestContext.CancellationToken);

        // Matched in memory: SubjectRef is an owned value and the provider cannot translate a predicate
        // over it. The sample is small enough that loading the specs to find one costs nothing.
        var specs = await context.InstanceSpecs
            .Include(candidate => candidate.Versions).ThenInclude(version => version.InputValues)
            .ToListAsync(TestContext.CancellationToken);

        var spec = specs.Single(candidate => candidate.SubjectRef.Id == component.Id);

        var effective = spec.EffectiveVersion;

        Assert.IsNotNull(effective);

        var resourceIds = await context.Resources
            .Select(resource => resource.Id)
            .ToListAsync(TestContext.CancellationToken);

        Assert.IsNotEmpty(
            component.Dependencies.Where(dependency =>
                dependency.Type == CatalogDependencyType.DependsOn
                && resourceIds.Contains(dependency.Target.Id)),
            "The order service runs on a resource and its catalogue entry names none, so nothing "
            + "authorises it to read that resource's outputs.");

        // Ports are a value the web-service blueprint asks the spec side for, not a column every
        // spec carries — so the assertion reads what this spec supplied for that input.
        Assert.Contains(
            "\"isPublic\":true",
            effective.FindValue("ports")?.Expression.ToString() ?? string.Empty,
            "A web service declares no public port, so nothing could reach it.");
    }

    // Why: production is the environment the slot model exists for, and an environment left in
    // PendingBinding renders as one that never came up.
    [TestMethod]
    public async Task ProductionIsAvailableAndSubdividedIntoSlots()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var environments = await context.Environments
            .Include(environment => environment.Versions)
            .ToListAsync(TestContext.CancellationToken);

        Assert.IsTrue(
            environments.TrueForAll(environment => environment.Status == EnvironmentStatus.Active),
            "Every seeded environment should be Active; whether one is usable is a fact about its instances.");

        Assert.IsTrue(
            environments.TrueForAll(environment => environment.EffectiveVersion is not null),
            "Every seeded environment should carry a published version, or it declares nothing.");

        var production = environments.Single(environment => environment.Stage.IsProduction);

        Assert.IsGreaterThanOrEqualTo(2, production.Slots.Count,
            "Production should be subdivided, or the slot model is never exercised.");

        // A version declaring named slots cannot also carry the implicit default — that would be a
        // phantom slot nothing places into.
        Assert.DoesNotContain(slot => slot.IsDefault, production.Slots);

        // Every declared slot should have been realised, or the environment is configured and empty.
        var instances = await context.SlotInstances.ToListAsync(TestContext.CancellationToken);

        foreach (var environment in environments)
        {
            var realised = instances
                .Where(instance => instance.EnvironmentRef.Id == environment.Id)
                .Select(instance => instance.SlotName)
                .ToHashSet(StringComparer.Ordinal);

            Assert.AreSequenceEqual(
                [.. environment.Slots.Select(slot => slot.Name)], [.. realised], SequenceOrder.InAnyOrder, $"'{environment.Name}' should have one realisation per declared slot.");
        }

        // Why: a realisation with no binding has nowhere to run, and the binding is the fact that makes
        // placement deterministic — so a sample that left one unbound would teach the wrong shape.
        Assert.IsTrue(
            instances.TrueForAll(instance => instance.Targets.Count > 0),
            "Every seeded realisation should be bound to an execution target.");

        // Why: the estate is two-tier on purpose. A preview environment bound to a production cluster
        // is the exact arrangement the hardened/non-hardened split exists to prevent, and nothing else
        // in the build would notice — the requirement would still be satisfied, just by the wrong target.
        var targets = await context.ExecutionTargets.ToListAsync(TestContext.CancellationToken);

        var productionTargetIds = targets
            .Where(target => target.Capabilities.Contains("hardened-runtime", StringComparer.OrdinalIgnoreCase))
            .Select(target => target.Id)
            .ToHashSet();

        foreach (var environment in environments.Where(candidate => !candidate.Stage.IsProduction))
        {
            var boundToProduction = instances
                .Where(instance => instance.EnvironmentRef.Id == environment.Id)
                .Where(instance => instance.Targets.Any(target => productionTargetIds.Contains(target.TargetRef.Id)))
                .ToList();

            Assert.IsEmpty(
                boundToProduction,
                $"'{environment.Name}' is not production and must not be bound to a hardened production cluster.");
        }

        // And the other half of the same claim: production must be on one.
        foreach (var instance in instances.Where(candidate =>
                     candidate.EnvironmentRef.Id == production.Id))
        {
            Assert.IsTrue(
                instance.Targets.Any(target => productionTargetIds.Contains(target.TargetRef.Id)),
                $"Production slot '{instance.SlotName}' should be bound to a hardened cluster.");
        }
    }

    // ── What the seeder writes is what publishing would accept ──
    //
    // The seeder writes through the aggregates, and the checks that hold a version to its blueprint's input
    // rows live in the application layer, at publish. So nothing stops a sample value the Portal would refuse
    // the moment somebody republished it — a sample that could not be edited without first being fixed.

    // Why: an environment's values were never compared with its landing zone, and a sample answering an input
    // the blueprint keeps for itself — or leaving a required one empty — would plan with the module's defaults.
    [TestMethod]
    public async Task EveryEnvironmentVersion_IsOneItsBlueprintAccepts()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var environments = await context.Environments
            .Include(environment => environment.Versions)
            .ToListAsync(TestContext.CancellationToken);

        foreach (var environment in environments)
        {
            var version = environment.EffectiveVersion!;
            var blueprintVersion = await new BlueprintRepository(context)
                .GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, TestContext.CancellationToken);

            var problems = EnvironmentVersionInputs.Problems(version, blueprintVersion!);

            Assert.IsEmpty(problems, $"'{environment.Name}': {string.Join(" ", problems)}");
        }
    }

    // Why: a spec version is checked against its blueprint's rows at publish, and the seeded ones never pass
    // through that check — a value for an input the chart closes, or one of the wrong type, would be a spec
    // nobody could republish. Its retention too: the order ledger asked for a snapshot its module cannot take, and
    // its placements could then never be torn down.
    [TestMethod]
    public async Task EverySpecVersion_IsOneItsBlueprintAccepts()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var validator = new InstanceSpecInputValidator(
            new ComponentRepository(context),
            new ResourceRepository(context),
            new SoftwareSystemRepository(context),
            new BlueprintRepository(context),
            new InstanceSpecRepository(context),
            new EnvironmentRepository(context),
            new EnvironmentInstanceRepository(context),
            new PlacementRuleRepository(context));

        var specs = await context.InstanceSpecs
            .Include(spec => spec.Versions).ThenInclude(version => version.InputValues)
            .ToListAsync(TestContext.CancellationToken);

        foreach (var spec in specs)
        {
            foreach (var version in spec.Versions)
            {
                await validator.EnsurePublishableAsync(
                    spec, version.VersionTag, version.BlueprintVersionRef, version.InputValues,
                    TestContext.CancellationToken, version.Intent, version.ReleaseGraph, version.Retention);
            }
        }
    }

    // Why: what a blueprint's type and level may read is the vocabulary's to say, and an input is checked for
    // the shape of what it reads rather than for that. A sample reading a name its blueprint's runs never carry
    // resolves to nothing at deployment, in the one catalogue every installation starts from.
    [TestMethod]
    public async Task EverySeededInput_ReadsOnlyWhatItsBlueprintsVocabularyOffers()
    {
        await SeedAsync();

        await using var context = _database.NewContext();

        var blueprints = await context.Blueprints
            .Include(blueprint => blueprint.Versions)
            .ToListAsync(TestContext.CancellationToken);

        foreach (var blueprint in blueprints)
        {
            foreach (var version in blueprint.Versions)
            {
                // The contract it is written against: its own foundation for a landing zone's slot level, else the
                // landing zones it runs on.
                var contract = version is EnvironmentBlueprintVersion environment
                    ? EnvironmentContract.ForSlotLevel(environment)
                    : EnvironmentContract.Of(
                    [
                        .. ((WorkloadBlueprintVersion)version).RunsOn
                            .Select(id => blueprints.Single(candidate => candidate.Id == id))
                            .Select(zone => (zone.Name.ToString(), (EnvironmentBlueprintVersion?)zone.LatestRunnable))
                    ]);

                foreach (var (level, input) in version.EveryInput)
                {
                    var offered = ValueVocabulary.For(blueprint.Type, level, contract)
                        .Select(name => name.Name)
                        .ToList();

                    foreach (var read in input.Value?.References() ?? [])
                    {
                        Assert.Contains(
                            name => Offers(name, read.ToString()), offered,
                            $"'{blueprint.Name}' {version.VersionTag}: '{input.Name}' reads '{read}', which a "
                            + $"blueprint of type {blueprint.Type} does not offer at its {level} level.");
                    }
                }
            }
        }

        static bool Offers(string name, string read) => string.Equals(name, read, StringComparison.Ordinal);
    }

    // Why: seeding runs on every start. A second run that inserted again would fail on the qualified-name
    // unique index and take the service down on its first restart.
    [TestMethod]
    public async Task SeedingIsIdempotent()
    {
        await SeedAsync();
        await SeedAsync();

        await using var context = _database.NewContext();

        Assert.AreEqual(Northwind.Groups.Length, await context.Groups.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(Northwind.Components.Length, await context.Components.CountAsync(TestContext.CancellationToken));
    }

    // Why: the sample is invented data, and an installation that acquired it because nobody said otherwise
    // would be a catalog of teams and production systems that do not exist.
    [TestMethod]
    public async Task NothingIsSeededUnlessItIsAskedFor()
    {
        await SeedAsync(enabled: false);

        await using var context = _database.NewContext();

        Assert.AreEqual(0, await context.Groups.CountAsync(TestContext.CancellationToken));
        Assert.AreEqual(0, await context.Components.CountAsync(TestContext.CancellationToken));
    }

    /// <summary>
    /// The sample organisation's own people.
    /// </summary>
    /// <remarks>
    /// The platform's seeded principals share the table and are not part of the sample: the administrator
    /// is Active where every invented person is Invited, and it belongs to whoever installed this rather
    /// than to Northwind. Asserting over the whole table would be asserting about both.
    /// </remarks>
    private static IQueryable<User> SampleUsers(OrchestratorDbContext context)
    {
        var invented = Northwind.Users.Select(user => $"{user.Mailbox}@{Northwind.MailDomain}").ToArray();

        return context.Users.AsNoTracking().Where(user => invented.Contains(user.Email));
    }

    /// <param name="enabled"></param>
    /// <param name="withPlatformPrincipals">
    /// Whether the essential seeder has already run. In a deployment it always has — the sample seeder is
    /// chained after it — and the principals it writes are what the sample's group membership and scope
    /// grants attach to. Defaulted on so the ordinary case is the one every test gets.
    /// </param>
    private async Task SeedAsync(
        bool enabled = true, bool withPlatformPrincipals = true, string? webhookTesterUrl = null, string? emulatorRoleArn = null,
        string? azureSubscriptionId = null, string cloud = SampleDataConfig.Aws, string emailDomain = Northwind.MailDomain,
        string? azureLocation = null, string? azureKubernetesVersion = null, string? azureNodeVmSize = null,
        string? awsAccountId = null, string? awsRoleArn = null, string ingressDomain = Northwind.IngressDomain,
        int? ingressPort = null)
    {
        await using var context = _database.NewContext();

        if (withPlatformPrincipals)
            await SeedPlatformPrincipalsAsync(context);

        var seeder = new SampleDataSeeder(
            new SampleDataConfig
            {
                Enabled = enabled,
                WebhookTesterUrl = webhookTesterUrl,
                EmulatorRoleArn = emulatorRoleArn,
                AzureSubscriptionId = azureSubscriptionId,
                Cloud = cloud,
                EmailDomain = emailDomain,
                AzureLocation = azureLocation,
                AzureKubernetesVersion = azureKubernetesVersion,
                AzureNodeVmSize = azureNodeVmSize,
                AwsAccountId = awsAccountId,
                AwsRoleArn = awsRoleArn,
                IngressDomain = ingressDomain,
                IngressPort = ingressPort
            },
            new StubCredentialProtector(),
            NullLogger<SampleDataSeeder>.Instance);

        await seeder.SeedAsync(context, TestContext.CancellationToken);
    }

    /// <summary>
    /// What <c>OrchestratorDbContextSeed</c> writes before the sample seeder is ever reached.
    /// </summary>
    /// <remarks>
    /// Restated here rather than invoked: the real one also writes the built-in groups, policies and placement
    /// rule, which these tests' totals would then count. What they need from it is the principals the sample
    /// attaches to. Each is guarded on already existing, the way the real one is: a test that seeds twice is
    /// testing idempotence, and this must not be the thing that fails.
    /// </remarks>
    private async Task SeedPlatformPrincipalsAsync(OrchestratorDbContext context)
    {
        if (!await context.Principals.AnyAsync(
                principal => principal.Id == GlobalAdminUser.Id, TestContext.CancellationToken))
        {
            context.Principals.Add(User.CreateSeeded(
                GlobalAdminUser.Id, GlobalAdminUser.Name, "admin@lembos.local",
                createdById: PlatformPrincipal.Id));
        }

        foreach (var builtIn in new[] { BuiltInRoles.Contributor, BuiltInRoles.Maintainer })
        {
            if (await context.Roles.AnyAsync(role => role.Id == builtIn.Id, TestContext.CancellationToken))
                continue;

            context.Roles.Add(Role.CreateSeeded(
                builtIn.Id, builtIn.Name, builtIn.Description, builtIn.Permissions,
                createdById: PlatformPrincipal.Id));
        }

        foreach (var declared in BuiltInServiceAccounts.All)
        {
            if (await context.Principals.AnyAsync(
                    principal => principal.Id == declared.Id, TestContext.CancellationToken))
            {
                continue;
            }

            context.Principals.Add(new ServiceAccount(
                declared.Name,
                createdById: PlatformPrincipal.Id,
                description: declared.Description,
                requiresDelegation: declared.RequiresDelegation,
                id: declared.Id,
                reachesWholeOrganization: declared.ReachesWholeOrganization));
        }

        await context.SaveChangesAsync(TestContext.CancellationToken);
    }
}

/// <summary>
/// Stands in for Data Protection, which the seeder needs only to have something to store.
/// </summary>
/// <remarks>
/// The seeder's credentials are the emulator's, which accept anything, so what matters here is that
/// material goes in as ciphertext and never as a readable field — not that the ciphertext is real.
/// </remarks>
internal sealed class StubCredentialProtector : ICredentialProtector
{
    public ProtectedSecret Protect(CredentialMaterial material) =>
        new("ciphertext", ICredentialProtector.Purpose, DateTimeOffset.UtcNow);

    public CredentialMaterial Unprotect(ProtectedSecret secret) => new();
}
