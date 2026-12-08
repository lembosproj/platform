using System.Text.Json;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// The root module is where the accounts a run reaches are configured. Published modules configure no provider and
/// declare no backend — which is what lets one module run against an emulator and a real account — so everything
/// that distinguishes them is written here, per run, from the sessions its targets issued (ADR011).
/// </summary>
[TestClass]
public class RootModuleTests
{
    private const string Emulator = "https://floci-aws-lembos.dev.localhost:4566/";
    private const string SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";

    private static readonly Guid State = Guid.CreateVersion7();
    private static readonly Guid Network = Guid.CreateVersion7();
    private static readonly Guid Cluster = Guid.CreateVersion7();

    private static TargetConnection Real() => new(null, false, "eu-west-1");

    private static TargetConnection Emulated() => new(Emulator, true, "eu-west-1");

    private static S3StateBackend Backend(bool useLockfile = false) =>
        new("lembos-tfstate", "eu-west-1", "payments/de/eks.tfstate",
            useLockfile ? new LockfileStateLock() : new DynamoTableStateLock("lembos-tfstate-locks"));

    private static IssuedSession Aws(string? emulator = null, string keyId = "AKIAEXAMPLE") =>
        new AwsSession(
            new AwsKeys(keyId, SecretKey, "token-" + keyId), "eu-west-1", emulator, emulator is not null,
            DateTimeOffset.UtcNow.AddHours(1));

    private static IssuedSession Kubernetes() =>
        new KubeTokenSession(
            "https://k8s.example.test:6443", "Q0E=", false, null, "kube-secret-token", DateTimeOffset.UtcNow.AddHours(1));

    private const string CloudflareToken = "cf-secret-token";

    private static IssuedSession Cloudflare() => new CloudflareSession(CloudflareToken, DateTimeOffset.UtcNow.AddHours(1));

    private const string AzureSecret = "azure-client-secret";
    private const string Subscription = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d";

    private static IssuedSession ServicePrincipal(string? emulator = null, string cloud = "public") =>
        new AzureServicePrincipalSession(
            "contoso", "11111111-1111-1111-1111-111111111111", AzureSecret, emulator ?? "https://login.microsoftonline.com",
            new AzureSubscriptionPlace(Subscription, cloud, emulator), DateTimeOffset.UtcNow.AddHours(1));

    private static TerraformWorkContext Context(TargetConnection connection, params ToolProvider[] providers) =>
        Context(connection, Backend(), providers);

    private static TerraformWorkContext Context(
        TargetConnection? connection, StateBackend state, params ToolProvider[] providers) =>
        new(
            new InstanceStepWork(Guid.CreateVersion7(), "init"), "landing-zone", "1.9.8", connection is null ? null : State,
            new ArtifactCoordinate("Oci", "ghcr.io/acme/modules", "landing-zone", "1.0.0", "sha256:abc", null),
            connection, state, [], "{}", false, Providers: providers);

    private string Secrets() => Path.Combine(Path.GetTempPath(), $"lembos-secrets-{Guid.CreateVersion7():N}");

    private ProviderSetup Setup(TerraformWorkContext context, IReadOnlyDictionary<Guid, IssuedSession> sessions)
    {
        var directory = Secrets();
        _cleanup.Add(directory);
        return ProviderWorkspace.Write(directory, context, sessions);
    }

    private readonly List<string> _cleanup = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var directory in _cleanup.Where(Directory.Exists))
            Directory.Delete(directory, recursive: true);
    }

    private static async Task<Dictionary<string, string>> RenderAsync(
        ProviderSetup providers,
        IReadOnlyDictionary<string, JsonElement>? variables = null,
        IReadOnlyList<string>? outputs = null,
        StateBackend? state = null,
        IReadOnlyList<ModuleImport>? imports = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"lembos-rootmodule-{Guid.CreateVersion7():N}");

        try
        {
            await RootModule.WriteAsync(
                directory, "../artifact/eks-cluster", providers, state ?? Backend(),
                variables ?? new Dictionary<string, JsonElement>(),
                outputs ?? [],
                imports ?? [],
                CancellationToken.None);

            return Directory.GetFiles(directory)
                .ToDictionary(
                    file => Path.GetFileName(file),
                    File.ReadAllText,
                    StringComparer.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private ProviderSetup Single(TargetConnection connection) =>
        Setup(Context(connection), new Dictionary<Guid, IssuedSession> { [State] = Aws(connection.EmulatorUrl) });

    // ── One account, as before modules were read ──

    // Why: a module's AWS resources carry the instance's marks with nothing asked of its author, through the provider
    // every resource is made by — so a cloud-side detector finds what Lembos made by a tag.
    [TestMethod]
    public async Task AModulesAwsResources_CarryTheInstancesMarks()
    {
        // Given
        var mark = new InstanceMark(Guid.CreateVersion7(), "resource");
        var context = Context(Real()) with { Mark = mark };

        // When
        var files = await RenderAsync(Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws() }));

        // Then
        var provider = files["provider.tf"];
        Assert.Contains("  default_tags {", provider);
        Assert.Contains($"\"lembos:instance\"      = \"{mark.InstanceId}\"", provider);
        Assert.Contains("\"lembos:instance-type\" = \"resource\"", provider);
    }

    // Why: work asked for before the marks renders as it did, with no tags its plan would show as a change.
    [TestMethod]
    public async Task WorkWithoutAMark_TagsNothing()
    {
        // When
        var files = await RenderAsync(Single(Real()));

        // Then
        Assert.DoesNotContain("default_tags", files["provider.tf"]);
    }

    // Why: a module missing from the endpoint list silently resolves to real AWS — which, with credentials
    // that happen to be valid, is the one failure worth spending a list to avoid.
    [TestMethod]
    public async Task AnEmulatedConnection_PointsEveryServiceAtTheEmulator()
    {
        // Given / When
        var files = await RenderAsync(Single(Emulated()));

        // Then
        var provider = files["provider.tf"];

        Assert.Contains("endpoints {", provider);
        foreach (var service in (string[])["s3", "eks", "iam", "sts", "ec2", "route53", "elbv2", "dynamodb"])
            Assert.Contains($"{service}", provider);

        Assert.Contains("skip_credentials_validation = true", provider);
        Assert.Contains("skip_requesting_account_id  = true", provider);
        Assert.Contains("s3_use_path_style           = true", provider);
    }

    [TestMethod]
    public async Task ARealConnection_TurnsNoChecksOffAndOverridesNothing()
    {
        // Given / When
        var provider = (await RenderAsync(Single(Real())))["provider.tf"];

        // Then — a real account gets the provider's own behaviour, unmodified.
        Assert.DoesNotContain("endpoints {", provider);
        Assert.DoesNotContain("skip_credentials_validation", provider);
        Assert.Contains("region = \"eu-west-1\"", provider);
    }

    // Why: a module never read names no provider; it is handed nothing by name, so it inherits the state's account.
    [TestMethod]
    public async Task AModuleNeverRead_InheritsTheStatesAccount_AndIsHandedNothingByName()
    {
        // Given / When
        var files = await RenderAsync(Single(Real()));

        // Then
        Assert.Contains("provider \"aws\" {", files["provider.tf"]);
        Assert.DoesNotContain("providers = {", files["main.tf"]);
    }

    // Why: a session's region is its partition's (us-east-1), where STS is asked. A provider that names no region
    // would otherwise build the slot in us-east-1, whatever region the slot or the state bucket says.
    [TestMethod]
    public async Task AProviderThatNamesNoRegion_TakesTheRunsRegion_NotTheSessionsPartitionDefault()
    {
        // Given
        var context = Context(Real(), new ToolProvider("aws", null, State, null));
        var setup = Setup(context, new Dictionary<Guid, IssuedSession>
        {
            [State] = new AwsSession(
                new AwsKeys("AKIASTATE", SecretKey, null), "us-east-1", null, false, DateTimeOffset.UtcNow.AddHours(1))
        });

        // When
        var provider = (await RenderAsync(setup))["provider.tf"];

        // Then
        Assert.Contains("region = \"eu-west-1\"", provider);
        Assert.DoesNotContain("us-east-1", provider);
    }

    // ── Several accounts and a cluster ──

    // Why: the module asks for aws, aws.network and kubernetes; each must be its own block, reading its own session,
    // and handed to the module by name — naming any cancels the inheritance of the rest.
    [TestMethod]
    public async Task EachProviderConfiguration_IsItsOwnBlock_ReadingItsOwnSession_AndHandedOverByName()
    {
        // Given
        var context = Context(
            Emulated(),
            new ToolProvider("aws", null, State, "eu-west-1"),
            new ToolProvider("aws", "network", Network, "us-east-1"),
            new ToolProvider("kubernetes", null, Cluster, null));
        var setup = Setup(context, new Dictionary<Guid, IssuedSession>
        {
            [State] = Aws(Emulator, "AKIASTATE"),
            [Network] = Aws(Emulator, "AKIANETWORK"),
            [Cluster] = Kubernetes()
        });

        // When
        var files = await RenderAsync(setup);

        // Then
        var provider = files["provider.tf"];
        Assert.Contains($"profile                  = \"target-{State:N}\"", provider);
        Assert.Contains("alias = \"network\"", provider);
        Assert.Contains($"profile                  = \"target-{Network:N}\"", provider);
        Assert.Contains("region = \"us-east-1\"", provider);
        Assert.Contains("provider \"kubernetes\" {", provider);
        Assert.Contains("config_path = ", provider);

        var main = files["main.tf"];
        Assert.Contains("aws = aws", main);
        Assert.Contains("aws.network = aws.network", main);
        Assert.Contains("kubernetes = kubernetes", main);
    }

    // Why: a saved plan and its JSON carry what is in the configuration and the variables, and the JSON goes to policy;
    // a key there would be a key in every place a plan is read.
    [TestMethod]
    public async Task NoSecret_ReachesAConfigurationFileOrTheVariables_OrTheToolsEnvironment()
    {
        // Given
        var context = Context(
            Real(), new ToolProvider("aws", "network", Network, null), new ToolProvider("kubernetes", null, Cluster, null));
        var setup = Setup(context, new Dictionary<Guid, IssuedSession>
        {
            [State] = Aws(),
            [Network] = Aws(keyId: "AKIANETWORK"),
            [Cluster] = Kubernetes()
        });

        // When
        var files = await RenderAsync(setup);

        // Then
        foreach (var (name, content) in files)
        {
            Assert.DoesNotContain(SecretKey, content, name);
            Assert.DoesNotContain("kube-secret-token", content, name);
        }

        Assert.DoesNotContain(value => value.Contains(SecretKey) || value.Contains("kube-secret-token"), setup.Environment.Values);
    }

    // Why: the files the secrets are in are this run's alone; readable by anyone else on the worker, they would be the
    // credentials of every account a run reaches.
    [TestMethod]
    public void TheSessions_AreWrittenReadableByTheWorkerAlone()
    {
        // Given
        var context = Context(Real(), new ToolProvider("kubernetes", null, Cluster, null));

        // When
        var setup = Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Cluster] = Kubernetes() });

        // Then
        if (OperatingSystem.IsWindows())
            return;

        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(setup.CredentialsFile));
        Assert.Contains(SecretKey, File.ReadAllText(setup.CredentialsFile));
    }

    [TestMethod]
    public void HelmIsPointedThroughTheEnvironment_AtOneClusterOnly()
    {
        // Given
        var other = Guid.CreateVersion7();
        var one = Context(Real(), new ToolProvider("helm", null, Cluster, null));
        var two = Context(
            Real(), new ToolProvider("helm", null, Cluster, null), new ToolProvider("helm", "edge", other, null));

        // When
        var setup = Setup(one, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Cluster] = Kubernetes() });
        var both = () => Setup(two, new Dictionary<Guid, IssuedSession>
        {
            [State] = Aws(),
            [Cluster] = Kubernetes(),
            [other] = Kubernetes()
        });

        // Then
        Assert.IsTrue(setup.Environment.ContainsKey("KUBE_CONFIG_PATH"));
        Assert.Contains("second cluster", Assert.ThrowsExactly<NotSupportedException>(both).Message);
    }

    // Why: Cloudflare's provider is not HashiCorp's. A root block said by its name alone would be read as
    // hashicorp/cloudflare, a provider the module does not use, and the module's own would go unconfigured.
    [TestMethod]
    public async Task ACloudflareAccount_IsConfiguredBySource_FromItsOwnTokenFile()
    {
        // Given
        var zones = Guid.CreateVersion7();
        var context = Context(
            Real(), new ToolProvider("cloudflare", null, Network, null), new ToolProvider("cloudflare", "zones", zones, null));
        var setup = Setup(context, new Dictionary<Guid, IssuedSession>
        {
            [State] = Aws(),
            [Network] = Cloudflare(),
            [zones] = new CloudflareSession("cf-other-token", DateTimeOffset.UtcNow.AddHours(1))
        });

        // When
        var files = await RenderAsync(setup);

        // Then
        var provider = files["provider.tf"];
        Assert.Contains("cloudflare = { source = \"cloudflare/cloudflare\" }", provider);
        Assert.AreEqual(1, provider.Split("required_providers").Length - 1);
        Assert.Contains($"api_token = trimspace(file(", provider);
        Assert.Contains($"cloudflare-{Network:N}", provider);
        Assert.Contains($"cloudflare-{zones:N}", provider);
        Assert.Contains("cloudflare.zones = cloudflare.zones", files["main.tf"]);

        foreach (var (name, content) in files)
            Assert.DoesNotContain(CloudflareToken, content, name);

        Assert.DoesNotContain(value => value.Contains(CloudflareToken), setup.Environment.Values);
    }

    // Why: the token is every zone of the account; readable by anyone else on the worker, it would be theirs too.
    [TestMethod]
    public void ACloudflareToken_IsWrittenReadableByTheWorkerAlone()
    {
        // Given
        var context = Context(Real(), new ToolProvider("cloudflare", null, Network, null));

        // When
        var setup = Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = Cloudflare() });

        // Then
        var file = ((CloudflareProviderBlock)setup.Blocks.Single()).TokenFile;
        Assert.AreEqual(CloudflareToken, File.ReadAllText(file));

        if (!OperatingSystem.IsWindows())
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    // Why: HashiCorp's providers are what a name alone means, so their sources are not said, and a root module that
    // needs no other carries no required_providers to drift from the module's.
    [TestMethod]
    public async Task HashiCorpsProviders_AreSaidByNameAlone()
    {
        // Given
        var setup = Single(Real());

        // When
        var files = await RenderAsync(setup);

        // Then
        Assert.DoesNotContain("required_providers", files["provider.tf"]);
    }

    // Why: a service principal's secret is every subscription it has a role on; read from a file of its own by each block,
    // never written into a configuration, a variable or the tool's environment.
    [TestMethod]
    public async Task AnAzureSubscription_IsSignedInToByItsServicePrincipal_FromItsOwnSecretFile()
    {
        // Given
        var context = Context(
            Real(), new ToolProvider("azurerm", null, Network, null), new ToolProvider("azapi", null, Network, null),
            new ToolProvider("azuread", null, Network, null));
        var setup = Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = ServicePrincipal(cloud: "usgovernment") });

        // When
        var files = await RenderAsync(setup);

        // Then
        var provider = files["provider.tf"];
        Assert.Contains("features {}", provider);
        Assert.Contains($"subscription_id = \"{Subscription}\"", provider);
        Assert.Contains("tenant_id       = \"contoso\"", provider);
        Assert.Contains($"client_secret_file_path = ", provider);
        Assert.Contains($"azure-{Network:N}", provider);
        Assert.Contains("client_secret   = trimspace(file(", provider);
        Assert.Contains("azapi = { source = \"azure/azapi\" }", provider);
        Assert.Contains("environment     = \"usgovernment\"", provider);
        Assert.Contains("use_cli         = false", provider);

        foreach (var (name, content) in files)
            Assert.DoesNotContain(AzureSecret, content, name);

        Assert.DoesNotContain(value => value.Contains(AzureSecret), setup.Environment.Values);

        if (!OperatingSystem.IsWindows())
        {
            var file = ((AzureProviderBlock)setup.Blocks[0]).SecretFile!;
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
    }

    // ── Google ──

    private const string GoogleToken = "ya29.minted-token";

    private static IssuedSession Minted(string? emulator = null, string universe = "googleapis.com") =>
        new GcpTokenSession(
            GoogleToken, "deploy@acme-sandbox.iam.gserviceaccount.com", new GcpProjectPlace("acme-sandbox", universe, emulator),
            DateTimeOffset.UtcNow.AddHours(1));

    // Why: the token acts as the account for its hour; read from a file of its own by each block, never written into a
    // configuration, a variable or the tool's environment. The region is the slot's, and both providers reach the project.
    [TestMethod]
    public async Task AGcpProject_IsReachedWithItsMintedToken_FromItsOwnFile_InTheSlotsRegion()
    {
        // Given
        var context = Context(
            Real(), new ToolProvider("google", null, Network, "europe-west1"), new ToolProvider("google-beta", null, Network, "europe-west1"));
        var setup = Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = Minted() });

        // When
        var files = await RenderAsync(setup);

        // Then
        var provider = files["provider.tf"];
        Assert.Contains("provider \"google\" {", provider);
        Assert.Contains("provider \"google-beta\" {", provider);
        Assert.Contains("project      = \"acme-sandbox\"", provider);
        Assert.Contains("region       = \"europe-west1\"", provider);
        Assert.Contains($"access_token = trimspace(file(", provider);
        Assert.Contains($"gcp-{Network:N}", provider);
        Assert.DoesNotContain("universe_domain", provider, "Google's own universe is the provider's default");
        Assert.DoesNotContain("custom_endpoint", provider);

        foreach (var (name, content) in files)
            Assert.DoesNotContain(GoogleToken, content, name);

        Assert.DoesNotContain(value => value.Contains(GoogleToken), setup.Environment.Values);

        if (!OperatingSystem.IsWindows())
        {
            var file = ((GoogleProviderBlock)setup.Blocks[0]).TokenFile!;
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
    }

    // Why: an emulated project's services must all be the emulator's, or a resource whose service was left out would be
    // sent to Google itself; a sovereign cloud is its universe.
    [TestMethod]
    public async Task AnEmulatedProject_PointsEveryServiceAtTheEmulator_AndASovereignOne_NamesItsUniverse()
    {
        // Given
        var emulated = Setup(
            Context(Real(), new ToolProvider("google", null, Network, null)),
            new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = Minted("https://floci-gcp.acme.test:4588/") });
        var sovereign = Setup(
            Context(Real(), new ToolProvider("google", null, Network, null)),
            new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = Minted(universe: "apis-tpczero.goog") });

        // When
        var toEmulator = (await RenderAsync(emulated))["provider.tf"];
        var toSovereign = (await RenderAsync(sovereign))["provider.tf"];

        // Then
        StringAssert.Contains(toEmulator, "\"https://floci-gcp.acme.test:4588/storage/v1/\"");
        StringAssert.Contains(toEmulator, "\"https://floci-gcp.acme.test:4588/compute/v1/\"");
        StringAssert.Contains(toEmulator, "iam_credentials_custom_endpoint");
        Assert.DoesNotContain("region", toEmulator, "a project with no region said gets none");
        StringAssert.Contains(toSovereign, "universe_domain = \"apis-tpczero.goog\"");
    }

    // Why: the instance's marks reach every Google resource with nothing asked of the module's author, spelled as Google's
    // labels allow; the worker's own identity is signed in as with no token at all.
    [TestMethod]
    public async Task AModulesGoogleResources_CarryTheMarksAsLabels_AndTheWorkersIdentity_TakesNoToken()
    {
        // Given
        var mark = new InstanceMark(Guid.CreateVersion7(), "resource");
        var context = Context(Real(), new ToolProvider("google", null, Network, null)) with { Mark = mark };
        var ambient = new GcpAmbientSession("googleapis.com", new GcpProjectPlace("acme-sandbox", "googleapis.com", null),
            DateTimeOffset.UtcNow.AddHours(1));

        // When
        var provider = (await RenderAsync(Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = ambient })))["provider.tf"];

        // Then
        Assert.Contains("default_labels = {", provider);
        Assert.Contains($"\"lembos-instance\"      = \"{mark.InstanceId}\"", provider);
        Assert.Contains("\"lembos-instance-type\" = \"resource\"", provider);
        Assert.DoesNotContain("access_token", provider);
    }

    // Why: a managed identity holds no secret; the block names which of the worker's identities to sign in as.
    [TestMethod]
    public async Task AManagedIdentity_IsNamedByItsClientId_WithNoSecret()
    {
        // Given
        var context = Context(Real(), new ToolProvider("azurerm", null, Network, null));
        var session = new AzureAmbientSession(
            "22222222-2222-2222-2222-222222222222", null, new AzureSubscriptionPlace(Subscription, "public", null),
            DateTimeOffset.UtcNow.AddHours(1));

        // When
        var files = await RenderAsync(Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = session }));

        // Then
        var provider = files["provider.tf"];
        Assert.Contains("use_msi = true", provider);
        Assert.Contains("client_id       = \"22222222-2222-2222-2222-222222222222\"", provider);
        Assert.DoesNotContain("client_secret", provider);
    }

    // Why: the instance's marks reach every azapi resource with nothing asked of the module's author, named as every
    // Azure resource type takes them; azurerm has no provider-wide tags, and an attribute it does not know fails the plan.
    [TestMethod]
    public async Task AModulesAzApiResources_CarryTheMarksAsDefaultTags_AndAzureRmIsGivenNone()
    {
        // Given
        var mark = new InstanceMark(Guid.CreateVersion7(), "resource");
        var providers = Context(
            Real(), new ToolProvider("azurerm", null, Network, null), new ToolProvider("azapi", null, Network, null));
        var context = providers with { Mark = mark };
        var sessions = new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = ServicePrincipal() };

        // When
        var provider = (await RenderAsync(Setup(context, sessions)))["provider.tf"];

        // Then
        var azapi = provider[provider.IndexOf("provider \"azapi\"", StringComparison.Ordinal)..];
        Assert.Contains("default_tags = {", azapi);
        Assert.Contains($"\"lembos-instance\"      = \"{mark.InstanceId}\"", azapi);
        Assert.Contains("\"lembos-instance-type\" = \"resource\"", azapi);
        Assert.HasCount(2, provider.Split("default_tags"));
    }

    // Why: an emulator answers for Entra and Resource Manager at one address; azurerm finds it by its metadata, azapi by
    // its endpoints, and azuread's Microsoft Graph is not there at all.
    [TestMethod]
    public async Task AnEmulatedSubscription_PointsEachProviderAtTheEmulator_AndRefusesGraph()
    {
        // Given
        const string emulator = "https://floci-az.acme.test:4578";
        var context = Context(
            Real(), new ToolProvider("azurerm", null, Network, null), new ToolProvider("azapi", null, Network, null));
        var graph = Context(Real(), new ToolProvider("azuread", null, Network, null));
        var sessions = new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = ServicePrincipal(emulator) };

        // When
        var provider = (await RenderAsync(Setup(context, sessions)))["provider.tf"];
        var refused = () => Setup(graph, sessions);

        // Then
        Assert.Contains("metadata_host   = \"floci-az.acme.test:4578\"", provider);
        Assert.Contains($"resource_manager_endpoint       = \"{emulator}/\"", provider);
        Assert.DoesNotContain("environment", provider);
        Assert.Contains("emulates no Microsoft Graph", Assert.ThrowsExactly<NotSupportedException>(refused).Message);
    }

    [TestMethod]
    public void AProviderThisWorkerWritesNothingFor_IsRefusedRatherThanImprovised()
    {
        var context = Context(Real(), new ToolProvider("vsphere", null, Network, null));

        var render = () => Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Network] = Aws() });

        Assert.Contains("writes no vsphere provider", Assert.ThrowsExactly<NotSupportedException>(render).Message);
    }

    // Why: a provider given a target of another kind would be configured from material it cannot read, and fail far
    // from the cause; refused where the two meet.
    [TestMethod]
    public void AProviderGivenATargetOfAnotherKind_IsRefused()
    {
        var context = Context(Real(), new ToolProvider("aws", "network", Cluster, null));

        var render = () =>
            Setup(context, new Dictionary<Guid, IssuedSession> { [State] = Aws(), [Cluster] = Kubernetes() });

        Assert.Contains("configures no aws provider", Assert.ThrowsExactly<InvalidOperationException>(render).Message);
    }

    // ── The backend ──

    // Why: the backend does not inherit the provider's endpoints, so an emulated run whose backend was
    // left alone would keep its state in real S3.
    [TestMethod]
    public void AnEmulatedBackend_KeepsItsStateInTheEmulatorToo()
    {
        // Given / When
        var config = RootModule.BackendConfig(Backend(), Emulated(), Single(Emulated()));

        // Then
        Assert.Contains(entry => entry.Contains("endpoints="), config);
        // The fixture's host, not a shortened form of it: this asserted "floci-aws:4566" while the
        // emulator moved to the name the app host actually resolves, so it failed on a spelling rather
        // than on the backend having lost its endpoints.
        Assert.Contains(entry => entry.Contains("floci-aws-lembos.dev.localhost:4566"), config);
        Assert.Contains("use_path_style=true", config);
    }

    // Why: with the keys in a file rather than the environment, a backend not told which profile is its own would
    // have no credentials at all, or the worker's.
    [TestMethod]
    public void TheBackend_ReadsTheStatesOwnProfile()
    {
        // Given / When
        var config = RootModule.BackendConfig(Backend(), Real(), Single(Real()));

        // Then
        Assert.Contains($"profile=target-{State:N}", config);
        Assert.Contains(entry => entry.StartsWith("shared_credentials_files=[", StringComparison.Ordinal), config);
        Assert.Contains("bucket=lembos-tfstate", config);
        Assert.Contains("key=payments/de/eks.tfstate", config);
        Assert.Contains("region=eu-west-1", config);
        Assert.Contains("dynamodb_table=lembos-tfstate-locks", config);
        Assert.DoesNotContain(entry => entry.StartsWith("endpoints=", StringComparison.Ordinal), config);
    }

    [TestMethod]
    public void OptingIntoLockfileLocking_ReplacesTheTableRatherThanAddingToIt()
    {
        // Given / When
        var config = RootModule.BackendConfig(Backend(useLockfile: true), Real(), Single(Real()));

        // Then
        Assert.Contains("use_lockfile=true", config);
        Assert.DoesNotContain(entry => entry.StartsWith("dynamodb_table=", StringComparison.Ordinal), config);
    }

    // Why: a key baked into a committed file is the classic way two environments end up sharing one state.
    [TestMethod]
    public async Task TheBackendBlockNamesNothing_SoAKeyCanNeverBeCommitted()
    {
        // Given / When
        var backend = (await RenderAsync(Single(Real())))["backend.tf"];

        // Then
        Assert.Contains("backend \"s3\" {}", backend);
        Assert.DoesNotContain("lembos-tfstate", backend);
    }

    // Why: state Lembos keeps is reached with the access the run was handed, and a saved plan keeps whatever the command
    // line gave the backend — so the access goes through the environment, and the block and its config say nothing.
    [TestMethod]
    public async Task StateLembosKeeps_IsAnHttpBackend_TheAccessToItInTheEnvironmentAlone()
    {
        // Given
        var state = new PlatformStateBackend("0f/eu/1a");

        // When
        var backend = (await RenderAsync(Single(Real()), state: state))["backend.tf"];
        var config = RootModule.BackendConfig(state, null, Single(Real()));
        var environment = RootModule.StateEnvironment(new Uri("https://orchestrator.test:8443/state/0f/eu/1a"), "lembos", "token");

        // Then
        Assert.Contains("backend \"http\" {}", backend);
        Assert.IsEmpty(config);
        Assert.AreEqual("https://orchestrator.test:8443/state/0f/eu/1a", environment["TF_HTTP_ADDRESS"]);
        Assert.AreEqual(environment["TF_HTTP_ADDRESS"], environment["TF_HTTP_LOCK_ADDRESS"]);
        Assert.AreEqual(environment["TF_HTTP_ADDRESS"], environment["TF_HTTP_UNLOCK_ADDRESS"]);
        Assert.AreEqual("token", environment["TF_HTTP_PASSWORD"]);
    }

    // Why: a module reaching nothing whose state Lembos keeps is handed no provider and no session, and must still render.
    [TestMethod]
    public void AModuleReachingNothing_IsGivenNoProvider()
    {
        var setup = Setup(Context(null, new PlatformStateBackend("0f/eu/1a")), new Dictionary<Guid, IssuedSession>());

        Assert.IsEmpty(setup.Blocks);
        Assert.IsNull(setup.StateProfile);
    }

    // Why: a Kubernetes backend reads its cluster from a kubeconfig, which is the run's session written 0600 — never a
    // token on the command line, which a saved plan would keep.
    [TestMethod]
    public async Task StateInACluster_IsAKubernetesBackend_ReadingTheClustersOwnSession()
    {
        // Given
        var state = new KubernetesStateBackend("lembos-0123456789abcdef01234567", "tfstate");
        var context = Context(Real(), state) with { TargetId = Cluster };

        // When
        var setup = Setup(context, new Dictionary<Guid, IssuedSession> { [Cluster] = Kubernetes() });
        var config = RootModule.BackendConfig(state, Real(), setup);
        var backend = (await RenderAsync(setup, state: state))["backend.tf"];

        // Then
        Assert.Contains("backend \"kubernetes\" {}", backend);
        Assert.Contains("secret_suffix=lembos-0123456789abcdef01234567", config);
        Assert.Contains("namespace=tfstate", config);
        Assert.Contains(entry => entry.StartsWith("config_path=", StringComparison.Ordinal), config);
        Assert.DoesNotContain(entry => entry.Contains("kube-secret-token"), config);
    }

    private static AzureRmStateBackend AzureState() =>
        new(Subscription, "usgovernment", "lembos-tfstate", "acmetfstate", "tfstate", "usgovvirginia", "platform/payments.tfstate");

    // Why: a state blob is reached with an Entra token, signed in as the subscription's provider blocks are and from
    // the same secret file. A storage account key would outlive the run; a secret on the command line would be kept in
    // a saved plan.
    [TestMethod]
    public async Task StateInAzure_IsAnAzureRmBackend_SignedInAsTheSubscriptionsProviders()
    {
        // Given
        var state = AzureState();
        var context = Context(Real(), state, new ToolProvider("azurerm", null, Network, null)) with { TargetId = Network };

        // When
        var setup = Setup(context, new Dictionary<Guid, IssuedSession> { [Network] = ServicePrincipal(cloud: "usgovernment") });
        var config = RootModule.BackendConfig(state, Real(), setup);
        var files = await RenderAsync(setup, state: state);

        // Then
        Assert.Contains("backend \"azurerm\" {}", files["backend.tf"]);
        foreach (var expected in (string[])["storage_account_name=acmetfstate", "container_name=tfstate",
                     "key=platform/payments.tfstate", $"subscription_id={Subscription}", "environment=usgovernment",
                     "use_azuread_auth=true", "use_cli=false", "tenant_id=contoso",
                     "client_id=11111111-1111-1111-1111-111111111111"])
            Assert.Contains(expected, config);

        var secretFile = config.Single(entry => entry.StartsWith("client_secret_file_path=", StringComparison.Ordinal));
        Assert.AreEqual(((AzureProviderBlock)setup.Blocks[0]).SecretFile!.Replace('\\', '/'), secretFile["client_secret_file_path=".Length..]);
        Assert.DoesNotContain(entry => entry.Contains(AzureSecret) || entry.StartsWith("access_key", StringComparison.Ordinal), config);

        foreach (var (name, content) in files)
            Assert.DoesNotContain(AzureSecret, content, name);
    }

    // Why: a managed identity has no secret to read; the backend asks the machine's endpoint, or AKS's federation where
    // the worker runs with it, as the provider blocks do.
    [TestMethod]
    public void StateInAzure_ReachedByAManagedIdentity_TakesNoSecret()
    {
        // Given
        var state = AzureState();
        var context = Context(Real(), state) with { TargetId = Network };
        var session = new AzureAmbientSession(
            "22222222-2222-2222-2222-222222222222", null, new AzureSubscriptionPlace(Subscription, "usgovernment", null),
            DateTimeOffset.UtcNow.AddHours(1));

        // When
        var config = RootModule.BackendConfig(state, Real(), Setup(context, new Dictionary<Guid, IssuedSession> { [Network] = session }));

        // Then
        Assert.Contains("use_msi=true", config);
        Assert.Contains("client_id=22222222-2222-2222-2222-222222222222", config);
        Assert.DoesNotContain(entry => entry.StartsWith("client_secret", StringComparison.Ordinal), config);
    }

    private static GcsStateBackend GcsState(string? emulator = null) =>
        ModulePreparer.GcsState("payments/de/eks", "platform", "acme-sandbox", "googleapis.com", emulator, "EU", null);

    // Why: the token a minted session signs in with must never reach a file or the backend's settings, which a saved plan
    // keeps; it reaches the backend through the environment, as the platform's own state's access does. The object sits
    // under the level's prefix and its address, in the bucket the platform names for the project.
    [TestMethod]
    public async Task StateInCloudStorage_IsAGcsBackend_ReadWithTheMintedTokenFromTheEnvironment()
    {
        // Given
        var state = GcsState();
        var context = Context(Real(), state, new ToolProvider("google", null, Network, null)) with { TargetId = Network };

        // When
        var setup = Setup(context, new Dictionary<Guid, IssuedSession> { [Network] = Minted() });
        var config = RootModule.BackendConfig(state, Real(), setup);
        var files = await RenderAsync(setup, state: state);

        // Then
        Assert.Contains("backend \"gcs\" {}", files["backend.tf"]);
        Assert.Contains($"bucket={GcsStateBucket.NameFor("acme-sandbox")}", config);
        Assert.Contains("prefix=platform/payments/de/eks", config);
        Assert.DoesNotContain(entry => entry.StartsWith("storage_custom_endpoint", StringComparison.Ordinal), config);
        Assert.AreEqual(GoogleToken, setup.Environment[ProviderWorkspace.GoogleTokenVariable]);
        Assert.DoesNotContain(entry => entry.Contains(GoogleToken), config);
        foreach (var (name, content) in files)
            Assert.DoesNotContain(GoogleToken, content, name);
    }

    // Why: an emulator is the backend's storage too, or the state would be written to Google; the worker's own identity
    // signs in as Google's libraries find it, with no token handed in.
    [TestMethod]
    public void StateInCloudStorage_AtAnEmulator_IsReachedThere_AndTheWorkersIdentity_TakesNoToken()
    {
        // Given
        var state = GcsState("http://floci-gcp.acme.test:4588");
        var context = Context(Real(), state) with { TargetId = Network };
        var ambient = new GcpAmbientSession("googleapis.com", new GcpProjectPlace("acme-sandbox", "googleapis.com", null),
            DateTimeOffset.UtcNow.AddHours(1));

        // When
        var setup = Setup(context, new Dictionary<Guid, IssuedSession> { [Network] = ambient });
        var config = RootModule.BackendConfig(state, Real(), setup);

        // Then
        Assert.Contains("storage_custom_endpoint=http://floci-gcp.acme.test:4588/storage/v1/", config);
        Assert.IsFalse(setup.Environment.ContainsKey(ProviderWorkspace.GoogleTokenVariable));
    }

    // Why: a google block given no token reads the one in the environment, so a block signed in as the worker's own
    // identity would act as the state project's account without a word. Refused rather than mixed.
    [TestMethod]
    public void StateReadWithAMintedToken_BesideABlockSignedInAsTheWorker_IsRefused()
    {
        // Given
        var other = Guid.CreateVersion7();
        var context = Context(Real(), GcsState(), new ToolProvider("google", "other", other, null)) with { TargetId = Network };
        var sessions = new Dictionary<Guid, IssuedSession>
        {
            [Network] = Minted(),
            [other] = new GcpAmbientSession("googleapis.com", new GcpProjectPlace("acme-other", "googleapis.com", null),
                DateTimeOffset.UtcNow.AddHours(1))
        };

        // When
        var refused = () => Setup(context, sessions);

        // Then
        Assert.Contains("google.other", Assert.ThrowsExactly<NotSupportedException>(refused).Message);
    }

    // ── The call ──

    [TestMethod]
    public async Task EveryVariableIsDeclaredAndForwardedToTheModule()
    {
        // Given
        var variables = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"name":"de","stamp":"de","region":"eu-west-1"}""")!;

        // When
        var files = await RenderAsync(Single(Emulated()), variables);

        // Then
        foreach (var name in variables.Keys)
        {
            Assert.Contains($"variable \"{name}\"", files["main.tf"]);
            Assert.Contains($"{name} = var.{name}", files["main.tf"]);
        }

        Assert.Contains("\"region\": \"eu-west-1\"", files["terraform.tfvars.json"]);
    }

    // Why: an output the schema promises and the module does not emit should fail at plan time, not
    // arrive as a completed provisioning missing a value its consumers read.
    [TestMethod]
    public async Task TheSchemasOutputsAreReExportedAtTheRoot()
    {
        // Given / When
        var outputs = (await RenderAsync(Single(Real()), outputs: ["cluster_endpoint", "vpc_id"]))["outputs.tf"];

        // Then
        Assert.Contains("output \"cluster_endpoint\"", outputs);
        Assert.Contains("value     = module.this.cluster_endpoint", outputs);
        Assert.Contains("output \"vpc_id\"", outputs);
    }

    // The module is called by path because it was already fetched and verified: re-resolving here would
    // let Terraform fetch something other than the artifact whose digest was checked.
    [TestMethod]
    public async Task TheModuleIsCalledByPathRatherThanByRegistryAddress()
    {
        // Given / When
        var main = (await RenderAsync(Single(Real())))["main.tf"];

        // Then
        Assert.Contains("source = \"../artifact/eks-cluster\"", main);
    }
    // Why: an adopted resource is brought under the state by the plan a person approves, so the root module carries an
    // import block for it, and nothing in the ID it was given can be read as Terraform's own template.
    [TestMethod]
    public void AnAdoptedResource_IsAnImportBlock_WithItsIdAsAPlainString()
    {
        var written = RootModule.Imports(
            [new ModuleImport("module.this.azurerm_subnet.this[\"snet-1\"]", "/subscriptions/s/subnets/snet-1${evil}")]);

        Assert.Contains("import {", written);
        Assert.Contains("  to = module.this.azurerm_subnet.this[\"snet-1\"]", written);
        Assert.Contains("  id = \"/subscriptions/s/subnets/snet-1$${evil}\"", written);
    }

    [TestMethod]
    public async Task NoImports_WriteNoImportsFile()
    {
        var files = await RenderAsync(Single(Real()));

        Assert.IsFalse(files.ContainsKey("imports.tf"));
    }

    // Why: the address is written as Terraform code, so only something shaped like a resource address is.
    [TestMethod]
    [DataRow("module.this.azurerm_subnet.a\n}\nresource \"x\" \"y\" {")]
    [DataRow("not an address")]
    public void AnAddressThatIsNotOne_IsRefused(string address) =>
        Assert.ThrowsExactly<InvalidOperationException>(() => RootModule.Imports([new ModuleImport(address, "id")]));
}
