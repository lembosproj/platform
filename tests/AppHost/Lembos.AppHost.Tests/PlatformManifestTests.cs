using System.Reflection;
using Lembos.AppHost.Platform;
using Lembos.Core.Configuration;

namespace Lembos.AppHost.Tests;

/// <summary>
/// What the platform contract actually sends, and to whom.
/// </summary>
/// <remarks>
/// The distribution is the part of this design most likely to go wrong quietly. A key sent to the wrong
/// component is simply ignored by the one that receives it; a key misspelled at this end lands in a section
/// the receiving service does not model. Neither shows up as a failure — the setting just has no effect, and
/// the contract goes on claiming otherwise.
/// <para>
/// Asserted against <c>Build</c>, which is pure, so none of this needs an app host or a running platform.
/// </para>
/// </remarks>
[TestClass]
public class PlatformManifestTests
{
    private static PlatformConfig WithGitHub()
    {
        var options = new PlatformConfig();
        options.UserManagement.Mode = "DirectorySourced";
        options.UserManagement.SecondFactor.RequiredForAdministrators = true;
        options.Integrations.SignIn["GitHub"] = new SignInProvider { Enabled = true, Type = "GitHub" };
        options.Directory.Group = "acme, acme-labs";
        options.Directory.Credential = "github-app";
        options.Integrations.Credentials["github-app"] = new InstallationCredential { Type = "GitHubApp", AppId = "12345" };
        return options;
    }

    /// <summary>
    /// Every section a service binds, paired with the component that binds it.
    /// </summary>
    /// <remarks>
    /// Discovered by reflecting for <see cref="IValidatableConfig"/> implementations and reading their
    /// <c>SectionName</c> constant, rather than from a checked-in list — a list would have to be updated by
    /// the same person who forgot to wire the setting.
    /// <para>
    /// Component-scoped rather than a flat set, so this catches a setting sent to the wrong service as well
    /// as one sent to nobody. Those fail identically at run time — the component that receives it ignores it,
    /// and the one that needed it falls back to a default — which is the whole class of mistake a
    /// distribution layer introduces.
    /// </para>
    /// <para>
    /// A null component means the configuration type is shared and may legitimately be bound anywhere.
    /// </para>
    /// </remarks>
    private static List<(string? Component, string Section)> BoundSections()
    {
        // Anchored on a real type per assembly rather than scanning what happens to be loaded. Assemblies
        // load lazily and `typeof(X)` in a discarded assignment is optimised away, so an AppDomain scan found
        // only Core — and the test passed by finding nothing to contradict, which is the failure mode a
        // reflection-based check is most prone to. Taking `.Assembly` from a type forces the load.
        (string? Component, Assembly Assembly)[] assemblies =
        [
            (null, typeof(Core.Organization.UserManagementConfig).Assembly),
            (null, typeof(ServiceDefaults.Api.Auth.ResourceServerConfig).Assembly),
            // Shared, and genuinely bound by two components: the Orchestrator and Identity each hold a
            // trigger table and dispatch from it. Named as an assembly rather than hardcoded as a section,
            // so a renamed section still has to be a real type with a real SectionName.
            (null, typeof(WorkflowTriggers.WorkflowTriggerOptions).Assembly),
            ("worker", typeof(Lembos.Platform.Worker.Workflows.DirectorySync.Configuration.GitHubDirectoryConfig).Assembly),
            ("orchestrator", typeof(Orchestrator.Infrastructure.Transcripts.TranscriptsConfig).Assembly)
        ];

        List<(string? Component, string Section)> bound =
        [
            // Identity binds its whole configuration into one root in one go rather than section by
            // section, so its roots are named here. Deliberately short: every entry is a section nothing
            // else checks, which is what the rest of this test exists to avoid.
            ("identity", "Identity"),
            ("identity", "OpenIdConnect"),

            // The internal listener's port. Bound through IdentityServerConfig like the two above — and
            // read by the endpoint filter that refuses an admin request arriving on any other port, which is
            // as bound as a setting gets.
            ("identity", "Internal"),

            // The Orchestrator's internal listener, for the same reason: bound by its host project, which the scan
            // below does not reach, and read by the gate that serves the internal schema on that port alone.
            ("orchestrator", "Internal")
        ];

        foreach (var (component, assembly) in assemblies)
        {
            bound.AddRange(SafeTypes(assembly)
                .Where(type => type is { IsClass: true, IsAbstract: false }
                               && typeof(IValidatableConfig).IsAssignableFrom(type))
                .Select(type => type.GetField("SectionName", BindingFlags.Public | BindingFlags.Static))
                .Select(field => field?.GetRawConstantValue() as string)
                .Where(section => !string.IsNullOrEmpty(section))
                .Select(section => (component, section!)));
        }

        return bound;
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(type => type is not null)!;
        }
    }

    // Why: the check the whole manifest exists for. A key whose section no service binds is a setting that
    // goes out and is never read — the contract's promise without its effect. Since the receiving services
    // bind strictly now, such a key would also fail their startup, but this catches it in a second rather
    // than after Postgres, Redis and Temporal have come up.
    [TestMethod]
    public void EverySettingLandsInASectionSomeServiceBinds()
    {
        var bound = BoundSections();

        // Guards against the scan finding nothing and the assertion below passing vacuously — which is how
        // this test failed silently once already.
        Assert.IsGreaterThanOrEqualTo(
            4, bound.Count(entry => entry.Component is "worker"),
            "The Worker's configuration types were not discovered; the scan is not seeing its assembly.");

        var unbound = PlatformConfiguration.Build(WithGitHub())
            .Where(setting => !bound.Any(entry =>
                (entry.Component is null || entry.Component == setting.Component)
                && setting.Key.StartsWith(entry.Section + ":", StringComparison.Ordinal)))
            .ToList();

        Assert.IsEmpty(
unbound,
            "The platform contract sends settings that no service binds:" + Environment.NewLine
            + string.Join(Environment.NewLine, unbound));
    }

    // Why: each internal listener is declared by the app host on its port and checked by its service against the port
    // it is handed, so each service has to be handed its own number, and only those two are. Swapped, each would serve
    // its internal surface on a port nothing reaches and refuse it on the one that is reached.
    [TestMethod]
    public void EachInternalPortReachesItsOwnService()
    {
        var options = new PlatformConfig();
        options.Identity.InternalPort = 9430;
        options.Orchestrator.InternalPort = 9431;

        var sent = PlatformConfiguration.Build(options)
            .Where(setting => setting.Key == "Internal:Port")
            .ToDictionary(setting => setting.Component, setting => setting.Value);

        Assert.HasCount(2, sent);
        Assert.AreEqual("9430", sent["identity"]);
        Assert.AreEqual("9431", sent["orchestrator"]);
    }

    // Why: the asymmetry is the reason this layer exists at all. One provider has to arrive as OAuth login settings in
    // Identity, as the credential that reads its roster in the Orchestrator — the only holder of that secret — and as
    // where to read in the Worker, which asks the broker for a token (ADR018). Collapsed into the same keys everywhere,
    // each service would be handed a credential that cannot do its job, and the Worker one it should not hold.
    [TestMethod]
    public void ReadingGitHub_ReachesEachComponentWithWhatItsJobNeeds()
    {
        var manifest = PlatformConfiguration.Build(WithGitHub());

        var identity = manifest.Where(setting => setting.Component is "identity" && setting.Key.Contains("GitHub")).ToList();
        var worker = manifest.Where(setting => setting.Component is "worker").ToList();
        var orchestrator = manifest
            .Where(setting => setting.Component is "orchestrator" && setting.Key.StartsWith("Credentials:Installation:github-app:"))
            .ToList();

        Assert.AreSequenceEqual(
            ["signin-github-client-id", "signin-github-client-secret"], identity.Where(s => s.SecretParameter is not null).Select(s => s.SecretParameter).ToList(), SequenceOrder.InAnyOrder, "Identity must get the OAuth application, which is what people sign in with.");

        Assert.AreEqual("credential-github-app-secret", orchestrator.Single(setting => setting.Key.EndsWith(":Secret")).SecretParameter);
        Assert.AreEqual("true", orchestrator.Single(setting => setting.Key.EndsWith(":Directory")).Value, "The App must be marked as what reads the directory.");

        Assert.AreEqual("acme, acme-labs", worker.Single(setting => setting.Key == "Directory:GitHub:Organization").Value);
        Assert.IsFalse(worker.Any(setting => setting.SecretParameter is not null && setting.Key.StartsWith("Directory:")), "The Worker must hold no directory secret.");
    }

    // Why: Identity owns what a type means — the issuer it spells, the claim it links by — so the contract has
    // to hand an entry over as it was written. Resolving it here as well would put the same rules in the app host
    // and, for the chart, in a Helm template, and the two would drift.
    [TestMethod]
    public void ASignInEntryReachesIdentityAsStated_AndNothingElse()
    {
        var options = new PlatformConfig();
        options.Integrations.SignIn["Entra"] = new SignInProvider
        {
            Enabled = true,
            Type = "Entra",
            TenantId = "contoso-tenant",
            Scopes = ["offline_access"]
        };

        var manifest = PlatformConfiguration.Build(options)
            .Where(setting => setting.Key.StartsWith("Identity:ExternalProviders:Entra:", StringComparison.Ordinal))
            .ToList();

        Assert.IsTrue(manifest.All(setting => setting.Component is "identity"));
        Assert.AreEqual("Entra", manifest.Single(setting => setting.Key.EndsWith(":Type")).Value);
        Assert.AreEqual("contoso-tenant", manifest.Single(setting => setting.Key.EndsWith(":TenantId")).Value);
        Assert.AreEqual("offline_access", manifest.Single(setting => setting.Key.EndsWith(":Scopes:0")).Value);
        Assert.IsFalse(manifest.Any(setting => setting.Key.EndsWith(":Issuer")), "An issuer was sent that nobody stated.");
        Assert.AreSequenceEqual(
            ["signin-entra-client-id", "signin-entra-client-secret"],
            manifest.Where(setting => setting.SecretParameter is not null).Select(setting => setting.SecretParameter).ToList(),
            SequenceOrder.InAnyOrder);
    }

    // Why: an installation credential's secret goes to the Orchestrator and nowhere else — the Worker asks it for what
    // one use needs (ADR018) — and every key it is declared with has to land in the section the Orchestrator binds, or
    // the credential the chart describes would never exist.
    [TestMethod]
    public void AnInstallationCredentialReachesTheOrchestratorAlone_WithItsSecretByName()
    {
        var options = new PlatformConfig();
        options.Integrations.Credentials["github"] = new InstallationCredential
        {
            Type = "GitHubApp",
            Namespace = "runtime",
            AppId = "42",
            Uses = { SourceAccess = { ["Git"] = ["https://github.com/acme", "https://github.com/acme-labs"] } }
        };

        var manifest = PlatformConfiguration.Build(options)
            .Where(setting => setting.Key.StartsWith("Credentials:", StringComparison.Ordinal))
            .ToList();
        var bound = BoundSections();

        Assert.IsTrue(manifest.All(setting => setting.Component is "orchestrator"));
        Assert.IsTrue(manifest.All(setting => bound.Any(entry =>
            entry.Component == "orchestrator" && setting.Key.StartsWith(entry.Section + ":", StringComparison.Ordinal))));
        Assert.AreEqual("GitHubApp", manifest.Single(setting => setting.Key == "Credentials:Installation:github:Type").Value);
        Assert.AreEqual("42", manifest.Single(setting => setting.Key == "Credentials:Installation:github:AppId").Value);
        Assert.AreEqual("runtime", manifest.Single(setting => setting.Key == "Credentials:Installation:github:Namespace").Value);
        Assert.AreEqual(
            "https://github.com/acme-labs",
            manifest.Single(setting => setting.Key == "Credentials:Installation:github:SourceAccess:Git:1").Value);
        Assert.AreEqual(
            "credential-github-secret",
            manifest.Single(setting => setting.Key == "Credentials:Installation:github:Secret").SecretParameter);
        Assert.IsFalse(PlatformConfiguration.Build(options).Any(setting =>
            setting.Component is not "orchestrator" && setting.SecretParameter == "credential-github-secret"));
    }

    // Why: a Google credential names its service account and a Cloudflare token its account. A field the contract does
    // not forward reaches the Orchestrator empty, and the domain refuses the credential at startup.
    [TestMethod]
    public void TheGoogleAndCloudflareFields_ReachTheOrchestrator_AndAnAmbientIdentityGetsNoSecret()
    {
        // Given
        var options = new PlatformConfig();
        options.Integrations.Credentials["gcp"] = new InstallationCredential
        {
            Type = "GcpImpersonation",
            ServiceAccount = "deployer@acme.iam.gserviceaccount.com"
        };
        options.Integrations.Credentials["cloudflare"] = new InstallationCredential
        {
            Type = "CloudflareApiToken",
            AccountId = "023e105f4ecef8ad9ca31a8372d0c353"
        };

        // When
        var manifest = PlatformConfiguration.Build(options);

        // Then
        Assert.AreEqual(
            "deployer@acme.iam.gserviceaccount.com",
            manifest.Single(setting => setting.Key == "Credentials:Installation:gcp:ServiceAccount").Value);
        Assert.AreEqual(
            "023e105f4ecef8ad9ca31a8372d0c353",
            manifest.Single(setting => setting.Key == "Credentials:Installation:cloudflare:AccountId").Value);
        Assert.IsFalse(manifest.Any(setting => setting.Key == "Credentials:Installation:gcp:Secret"));
        Assert.AreEqual(
            "credential-cloudflare-secret",
            manifest.Single(setting => setting.Key == "Credentials:Installation:cloudflare:Secret").SecretParameter);
    }

    // Why: the Worker provisions every account with the directory's provider name, and Identity links people by the
    // entry's name as it is spelled. "GitHub" in the directory and "github" as the entry are one entry to the
    // contract, but would be two providers to the accounts — and every person a leaver.
    [TestMethod]
    public void TheDirectoryProviderIsSentAsTheEntrySpellsIt()
    {
        var options = WithGitHub();
        options.Integrations.SignIn.Remove("GitHub");
        options.Integrations.SignIn["github"] = new SignInProvider { Enabled = true, Type = "GitHub" };

        var provider = PlatformConfiguration.Build(options).Single(setting => setting.Key == "Directory:Schedule:Provider");

        Assert.AreEqual("github", provider.Value);
    }

    // Why: the GitHub App is a directory's credential. A self-managed platform signing people in with GitHub reads
    // no roster, so sending the App to the Worker would turn on a sync for a mode that has nothing to reconcile.
    [TestMethod]
    public void TheGitHubAppReachesTheWorker_OnlyForADirectorySourcedPlatform()
    {
        var options = WithGitHub();
        options.UserManagement.Mode = "SelfManaged";

        Assert.IsFalse(PlatformConfiguration.Build(options).Any(setting => setting.Key.StartsWith("Directory:GitHub:")));
    }

    // Why: a directory is read from the same instance its sign-in is — one pointed at a different instance would list
    // ids no sign-in ever presents — and with no secret in the Worker: the credential that reads it is the
    // Orchestrator's to hold and the broker's to issue from (ADR018).
    [TestMethod]
    [DataRow("GitLab", "https://git.example.org", "Directory:GitLab:Url", "GitLabToken")]
    [DataRow("Entra", null, null, "EntraApp")]
    [DataRow("Okta", "https://acme.okta.com", "Directory:Okta:Url", "OktaToken")]
    public void ADirectoryReadsTheSameInstanceAsItsSignIn_WithNoSecretInTheWorker(
        string type, string? url, string? key, string credentialType)
    {
        var options = new PlatformConfig();
        options.UserManagement.Mode = "DirectorySourced";
        options.Directory.Provider = "Corporate";
        options.Directory.Group = "the-group";
        options.Directory.Credential = "reader";
        options.Integrations.SignIn["Corporate"] = new SignInProvider { Enabled = true, Type = type, Url = url, TenantId = "contoso" };
        options.Integrations.Credentials["reader"] = new InstallationCredential { Type = credentialType, AppId = "client", TenantId = "contoso" };

        var manifest = PlatformConfiguration.Build(options);
        var worker = manifest.Where(setting => setting.Component is "worker").ToList();

        if (key is not null)
            Assert.AreEqual(url, worker.Single(setting => setting.Key == key).Value);

        Assert.AreEqual("the-group", worker.Single(setting => setting.Key == $"Directory:{type}:Group").Value);
        Assert.IsFalse(worker.Any(setting => setting.SecretParameter is not null && setting.Key.StartsWith("Directory:")));
        Assert.AreEqual("true", manifest.Single(setting => setting.Key == "Credentials:Installation:reader:Directory").Value);
        Assert.IsFalse(worker.Any(setting => setting.Key.StartsWith("Directory:GitHub:")));
    }

    // Why: a sign-in through the directory's provider is asked whether the person is a member (ADR010), and Identity
    // can ask only about the group it is told — told nothing, it lets every arrival wait for the sync and every leaver in.
    [TestMethod]
    public void TheDirectoryReachesIdentity_OnlyForADirectorySourcedPlatform()
    {
        var identity = PlatformConfiguration.Build(WithGitHub()).Where(setting => setting.Component is "identity").ToList();

        Assert.AreEqual("GitHub", identity.Single(setting => setting.Key == "Identity:Directory:Provider").Value);
        Assert.AreEqual("acme, acme-labs", identity.Single(setting => setting.Key == "Identity:Directory:Group").Value);

        var selfManaged = WithGitHub();
        selfManaged.UserManagement.Mode = "SelfManaged";

        Assert.IsFalse(PlatformConfiguration.Build(selfManaged).Any(setting => setting.Key.StartsWith("Identity:Directory:")));
    }

    // Why: the Orchestrator offers Slack, and issues the app's token to the Notifier, only for the credential marked as
    // posting — sent nowhere, Slack would never be offered however the app was declared.
    [TestMethod]
    public void TheSlackAppThatPosts_IsMarkedSoToTheOrchestrator()
    {
        var options = new PlatformConfig();
        options.Integrations.Credentials["slack"] = new InstallationCredential { Type = "SlackApp", Uses = { Notifications = true } };

        Assert.AreEqual("true", PlatformConfiguration.Build(options)
            .Single(setting => setting is { Component: "orchestrator", Key: "Credentials:Installation:slack:Notifications" }).Value);
    }

    // Why: the Orchestrator offers Teams, and mints the bot's tokens for the Notifier, only for the credential marked as
    // posting — and only with the app and tenant it asks Entra for them as; the client secret is a secret, never a value.
    [TestMethod]
    public void TheTeamsBotThatPosts_IsMarkedSoToTheOrchestrator_WithItsAppAndTenant()
    {
        var options = new PlatformConfig();
        options.Integrations.Credentials["teams"] = new InstallationCredential
        {
            Type = "TeamsBot",
            AppId = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d",
            TenantId = "72f988bf-86f1-41af-91ab-2d7cd011db47",
            Uses = { Notifications = true }
        };

        var orchestrator = PlatformConfiguration.Build(options).Where(setting => setting.Component == "orchestrator").ToList();

        Assert.AreEqual("TeamsBot", orchestrator.Single(setting => setting.Key == "Credentials:Installation:teams:Type").Value);
        Assert.AreEqual("true", orchestrator.Single(setting => setting.Key == "Credentials:Installation:teams:Notifications").Value);
        Assert.AreEqual("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", orchestrator.Single(setting => setting.Key == "Credentials:Installation:teams:AppId").Value);
        Assert.AreEqual("72f988bf-86f1-41af-91ab-2d7cd011db47", orchestrator.Single(setting => setting.Key == "Credentials:Installation:teams:TenantId").Value);
        Assert.AreEqual("credential-teams-secret", orchestrator.Single(setting => setting.Key == "Credentials:Installation:teams:Secret").SecretParameter);
    }

    // Why: the Orchestrator issues the relay to the Notifier, and offers email, only for the credential marked so; and a
    // relay without a login has no secret to ask for, which a setting pointing at one would refuse to start without.
    [TestMethod]
    public void TheRelayThatSendsMail_IsMarkedSo_WithHowItIsReached_AndNoSecretWithoutALogin()
    {
        var options = new PlatformConfig();
        options.Integrations.Credentials["mail"] = new InstallationCredential
        {
            Type = "SmtpRelay",
            Url = "smtp://mail.example.org",
            Security = "Tls",
            Uses = { Mail = true, Notifications = true }
        };

        var orchestrator = PlatformConfiguration.Build(options).Where(setting => setting.Component == "orchestrator").ToList();

        Assert.AreEqual("true", orchestrator.Single(setting => setting.Key == "Credentials:Installation:mail:Mail").Value);
        Assert.AreEqual("true", orchestrator.Single(setting => setting.Key == "Credentials:Installation:mail:Notifications").Value);
        Assert.AreEqual("Tls", orchestrator.Single(setting => setting.Key == "Credentials:Installation:mail:Security").Value);
        Assert.IsFalse(orchestrator.Any(setting => setting.Key == "Credentials:Installation:mail:Secret"));
    }

    // Why: the Orchestrator is where people are created, invited or provisioned, so it is the one that gives them the
    // role they start with — sent anywhere else, it would be ignored and everybody would start with Viewer.
    [TestMethod]
    public void TheDefaultRoleReachesTheOrchestrator()
    {
        var options = new PlatformConfig();
        options.UserManagement.DefaultRole = "Contributor";

        Assert.AreEqual("Contributor", PlatformConfiguration.Build(options)
            .Single(setting => setting is { Component: "orchestrator", Key: "UserManagement:DefaultRole" }).Value);
    }

    // Why: a rewrite is sent only when it says something; an empty list sent as a key would read as "nothing" to the
    // receiver and blank every address, where unsent it keeps the provider's own.
    [TestMethod]
    public void SelectorsAreSentWhereTheyAreRewritten_AndNowhereElse()
    {
        var options = WithGitHub();
        options.Directory.Attributes.Email = ["primaryEmail", "email"];
        options.Integrations.SignIn["GitHub"].Claims.Name = ["login"];

        var manifest = PlatformConfiguration.Build(options);

        Assert.AreSequenceEqual(["primaryEmail", "email"],
            manifest.Where(setting => setting.Key.StartsWith("Directory:Attributes:Email:")).Select(setting => setting.Value).ToList());
        Assert.IsFalse(manifest.Any(setting => setting.Key.StartsWith("Directory:Attributes:Name")));
        Assert.AreEqual("login",
            manifest.Single(setting => setting.Key == "Identity:ExternalProviders:GitHub:Claims:Name:0").Value);
    }

    // Why: two rows for one person, and they are only one person if the address matches exactly. Supplied
    // separately they would drift, and the administrator would sign in as one identifier while being absent
    // from every list of users as the other.
    [TestMethod]
    public void TheBootstrapAdminAddressIsOneValueSentToBothServices()
    {
        var options = new PlatformConfig();
        options.UserManagement.BootstrapAdmin.Email = "boss@example.test";

        var addresses = PlatformConfiguration.Build(options)
            .Where(setting => setting.Key is "Identity:DefaultAdmin:Email")
            .ToList();

        Assert.AreSequenceEqual(
            ["identity", "orchestrator"], addresses.Select(setting => setting.Component).ToList(), SequenceOrder.InAnyOrder);

        Assert.IsTrue(addresses.All(setting => setting.Value == "boss@example.test"));

        // The password is Identity's alone: it is the only service that holds credentials.
        var passwords = PlatformConfiguration.Build(options)
            .Where(setting => setting.Key is "Identity:DefaultAdmin:Password")
            .ToList();

        Assert.HasCount(1, passwords);
        Assert.AreEqual("identity", passwords[0].Component);
    }

    // Why: the mode is the one setting whose whole value is that everybody has the same answer. A component
    // left out does not fail — it falls back to its own default, which is how the platform ends up accepting
    // an edit that the next sync reverts.
    [TestMethod]
    public void TheModeReachesEveryComponent()
    {
        var recipients = PlatformConfiguration.Build(new PlatformConfig())
            .Where(setting => setting.Key is "UserManagement:Mode")
            .Select(setting => setting.Component)
            .ToList();

        Assert.AreSequenceEqual(
            ["identity", "orchestrator", "portal", "worker"], recipients, SequenceOrder.InAnyOrder);
    }

    // Why: a hosted AI tool's address that does not reach Identity is refused at sign-in, on a page that names neither
    // the setting nor the operator.
    [TestMethod]
    public void AnAiToolsAddress_JoinsTheClientItSignsInThrough()
    {
        var config = new PlatformConfig { Mcp = { RedirectUris = ["https://tool.example.org/callback"] } };

        var setting = Assert.ContainsSingle(
            PlatformConfiguration.Build(config).Where(each => each.Key.Contains("lembos-mcp", StringComparison.Ordinal)));

        Assert.AreEqual("identity", setting.Component);
        Assert.AreEqual("OpenIdConnect:Applications:lembos-mcp:AdditionalRedirectUris:0", setting.Key);
        Assert.AreEqual("https://tool.example.org/callback", setting.Value);
    }

    // Why: a secret that reached the manifest as a literal would be written into the deployment description
    // and, later, into a Helm values file. The distinction has to hold at this boundary, because everything
    // downstream reads it to decide between a plain value and a secretKeyRef.
    [TestMethod]
    public void NoSecretIsCarriedAsALiteral()
    {
        foreach (var setting in PlatformConfiguration.Build(WithGitHub()))
        {
            Assert.IsTrue(
                setting.Value is null ^ setting.SecretParameter is null,
                $"{setting.Key} is neither exactly a literal nor exactly a secret reference.");

            if (setting.SecretParameter is not null)
                Assert.IsNull(setting.Value, $"{setting.Key} carries a secret's value in the manifest.");
        }
    }

    // Why: culture. A double rendered on a machine with a comma decimal separator produces "0,2", which the
    // receiving binder rejects outright — a startup failure that happens on some developers' machines and no
    // others, which is the hardest kind to be told about.
    [TestMethod]
    public void NumbersAreRenderedInvariantly()
    {
        var original = Thread.CurrentThread.CurrentCulture;

        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

            var ratio = PlatformConfiguration.Build(new PlatformConfig())
                .Single(setting => setting.Key is "Directory:Deprovisioning:MaxRatio");

            Assert.AreEqual("0.2", ratio.Value);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }

    // Why: unset means "decide by environment", and only Identity knows its environment. A value sent for it
    // would decide the rule for every place the app host runs — and in the chart, which mirrors this
    // distribution, it would switch the rule off in production by writing the Development answer down.
    [TestMethod]
    public void TheAdministratorRuleReachesIdentityOnlyWhenStated()
    {
        const string key = "Identity:Login:SecondFactor:RequiredForAdministrators";

        Assert.IsFalse(PlatformConfiguration.Build(new PlatformConfig()).Any(setting => setting.Key is key),
            "An unset rule was sent, deciding what Identity's environment should.");

        foreach (var required in new[] { true, false })
        {
            var options = new PlatformConfig();
            options.UserManagement.SecondFactor.RequiredForAdministrators = required;

            var sent = PlatformConfiguration.Build(options).Where(setting => setting.Key is key).ToList();

            Assert.HasCount(1, sent);
            Assert.AreEqual("identity", sent[0].Component);
            Assert.AreEqual(required ? "true" : "false", sent[0].Value);
        }
    }
}
