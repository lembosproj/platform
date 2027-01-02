using Lembos.AppHost.Platform;
using Microsoft.Extensions.Configuration;

namespace Lembos.AppHost.Tests;

/// <summary>
/// What the app host refuses to start on.
/// </summary>
/// <remarks>
/// Each of these was previously a failure that surfaced somewhere unrelated to its cause: a missing secret
/// took the whole graph down with a parameter-resolution error naming neither the setting that required it
/// nor the command that supplies it, and a directory-sourced platform with no directory started perfectly and
/// onboarded nobody, forever.
/// <para>
/// The messages are asserted, not just the failure. An error nobody reads is worth as little as no error —
/// and the whole reason for validating here rather than letting the value fail at first use is that the app
/// host is the only place that can name the setting, the key, and the fix together.
/// </para>
/// </remarks>
[TestClass]
public class PlatformContractTests
{
    private static IConfiguration Secrets(params string[] present) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(present.ToDictionary(name => $"Parameters:{name}", string? (_) => "set"))
            .Build();

    private static PlatformConfig Valid() => new();

    private static string FailureFrom(PlatformConfig options, IConfiguration configuration) =>
        Assert.ThrowsExactly<InvalidOperationException>(
            () => PlatformConfigurationValidator.Validate(options, configuration)).Message;

    // Why: the defaults have to be one of the things that passes. A validator strict enough to reject them
    // would be discovered by the first person to clone the repository.
    [TestMethod]
    public void TheDefaultContractIsValid() =>
        PlatformConfigurationValidator.Validate(Valid(), Secrets());

    // Why: notifications are posted with a Slack app's token; marked on another type, every post would hand that
    // credential's secret to Slack — and two marked would leave each delivery choosing which app speaks.
    [TestMethod]
    public void PostingNotifications_IsOneSlackAppsUse()
    {
        var options = Valid();
        options.Integrations.Credentials["registry"] = new InstallationCredential
        {
            Type = "HttpsToken",
            Url = "https://registry.example.org",
            Uses = { Notifications = true }
        };

        Assert.Contains("uses:notifications", FailureFrom(options, Secrets("credential-registry-secret")));

        var two = Valid();
        two.Integrations.Credentials["slack"] = new InstallationCredential { Type = "SlackApp", Uses = { Notifications = true } };
        two.Integrations.Credentials["other"] = new InstallationCredential { Type = "SlackApp", Uses = { Notifications = true } };

        Assert.Contains("One Slack app", FailureFrom(two, Secrets("credential-slack-secret", "credential-other-secret")));
    }

    // Why: a Teams bot posts as a Slack app does — its own chat, one bot — and beside one Slack app, since each is its
    // own channel's.
    [TestMethod]
    public void PostingNotifications_IsOneTeamsBotsUse_Too()
    {
        var both = Valid();
        both.Integrations.Credentials["slack"] = new InstallationCredential { Type = "SlackApp", Uses = { Notifications = true } };
        both.Integrations.Credentials["teams"] = Bot();

        PlatformConfigurationValidator.Validate(both, Secrets("credential-slack-secret", "credential-teams-secret"));

        var two = Valid();
        two.Integrations.Credentials["teams"] = Bot();
        two.Integrations.Credentials["other"] = Bot();

        Assert.Contains("One Teams bot", FailureFrom(two, Secrets("credential-teams-secret", "credential-other-secret")));
    }

    private static InstallationCredential Bot() => new()
    {
        Type = "TeamsBot",
        AppId = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d",
        TenantId = "72f988bf-86f1-41af-91ab-2d7cd011db47",
        Uses = { Notifications = true }
    };

    // Why: the platform's mail goes out through one relay's login; marked on another type, every message would offer
    // that credential's secret to an SMTP server, and email notifications are sent as mail — through that relay.
    [TestMethod]
    public void SendingMail_IsOneRelaysUse_AndANotifyingRelaySendsIt()
    {
        var options = Valid();
        options.Integrations.Credentials["registry"] = new InstallationCredential
        {
            Type = "HttpsToken",
            Url = "https://registry.example.org",
            Uses = { Mail = true }
        };

        Assert.Contains("uses:mail", FailureFrom(options, Secrets("credential-registry-secret")));

        var two = Valid();
        two.Integrations.Credentials["mail"] = new InstallationCredential { Type = "SmtpRelay", Url = "smtp://a.example.org", Uses = { Mail = true } };
        two.Integrations.Credentials["other"] = new InstallationCredential { Type = "SmtpRelay", Url = "smtp://b.example.org", Uses = { Mail = true } };

        Assert.Contains("One relay", FailureFrom(two, Secrets()));

        var notifyingOnly = Valid();
        notifyingOnly.Integrations.Credentials["mail"] = new InstallationCredential
        {
            Type = "SmtpRelay",
            Url = "smtp://mail.example.org",
            Uses = { Notifications = true }
        };

        Assert.Contains("without uses:mail", FailureFrom(notifyingOnly, Secrets()));
    }

    // Why: two processes binding one port fail on whichever starts second, so the symptom moves between runs — the
    // gateway one day, the Orchestrator's internal listener the next — and names neither setting.
    [TestMethod]
    [DataRow(8080, DisplayName = "the gateway's HTTP port")]
    [DataRow(8433, DisplayName = "the gateway's HTTPS port")]
    [DataRow(8430, DisplayName = "Identity's internal port")]
    public void AnInternalPortSomethingElseBinds_IsRefused(int port)
    {
        var options = Valid();
        options.Orchestrator.InternalPort = port;

        var failure = FailureFrom(options, Secrets());

        Assert.Contains($"platform:orchestrator:internalPort is {port}", failure);
    }

    // Why: THE check worth having. This configuration is not broken in any way a service can detect —
    // everything starts, everything is healthy, invitations are refused because that is correct in this mode,
    // and nothing ever provisions anybody because there is no directory to read.
    [TestMethod]
    public void DirectorySourcedWithNoDirectoryIsRefused()
    {
        var options = Valid();
        options.UserManagement.Mode = "DirectorySourced";

        var failure = FailureFrom(options, Secrets());

        Assert.Contains("platform:userManagement:mode", failure);
        Assert.Contains("Nobody would ever be onboarded", failure);
    }

    // Why: enabling an integration is what makes its credentials required, so the refusal has to name the
    // setting that caused it and the command that fixes it. Without this the operator sees a parameter
    // resolution failure and has to work backwards to the flag they just turned on.
    [TestMethod]
    public void ReadingADirectoryWithoutItsCredentialsNamesEachOneAndHowToSetIt()
    {
        var options = Valid();
        options.UserManagement.Mode = "DirectorySourced";
        options.Directory.Group = "acme";
        options.Directory.Credential = "github-app";
        options.Integrations.SignIn["GitHub"] = new SignInProvider { Enabled = true, Type = "GitHub" };
        options.Integrations.Credentials["github-app"] = new InstallationCredential { Type = "GitHubApp", AppId = "12345" };

        var failure = FailureFrom(options, Secrets("signin-github-client-id"));

        // The one that is set is not complained about; the two that are missing are, by name.
        Assert.IsFalse(failure.Contains("'signin-github-client-id'", StringComparison.Ordinal));

        foreach (var missing in new[] { "signin-github-client-secret", "credential-github-app-secret" })
        {
            Assert.Contains(missing, failure);
            Assert.Contains($"aspire secret set Parameters:{missing}", failure);
        }
    }

    // Why: the directory is read with an installation credential the broker issues from (ADR018). Leaving it unnamed,
    // or naming one that cannot read this provider, would provision nobody and say so only inside a failing sync.
    [TestMethod]
    [DataRow(null, "platform:directory:credential is empty")]
    [DataRow("missing", "names 'missing', which no enabled entry")]
    [DataRow("token", "a GitHub directory is read with a GitHubApp")]
    public void ADirectoryWithoutACredentialThatCanReadIt_IsRefused(string? credential, string expected)
    {
        var options = Valid();
        options.UserManagement.Mode = "DirectorySourced";
        options.Directory.Group = "acme";
        options.Directory.Credential = credential;
        options.Integrations.SignIn["GitHub"] = new SignInProvider { Enabled = true, Type = "GitHub" };
        options.Integrations.Credentials["token"] = new InstallationCredential { Type = "GitLabToken" };

        var failure = FailureFrom(options, Secrets("signin-github-client-id", "signin-github-client-secret", "credential-token-secret"));

        Assert.Contains(expected, failure);
    }

    // Why: the GitHub App reads a roster, and a platform that reads none has no use for it. Requiring it of
    // everyone who only wants people to sign in with GitHub would make them register an App they never call.
    [TestMethod]
    public void SigningInWithGitHub_NeedsOnlyItsClient_WhenNoDirectoryIsRead()
    {
        var options = Valid();
        options.Integrations.SignIn["GitHub"] = new SignInProvider { Enabled = true, Type = "GitHub" };

        PlatformConfigurationValidator.Validate(
            options, Secrets("signin-github-client-id", "signin-github-client-secret"));
    }

    // Why: the directory's ids and the sign-in's have to be the same provider's, and a type no directory is read
    // through would provision nobody — every account the platform knows would look like a leaver on the first run.
    [TestMethod]
    public void ADirectoryThroughASignInWithNoDirectory_IsRefused()
    {
        var options = Valid();
        options.UserManagement.Mode = "DirectorySourced";
        options.Directory.Provider = "Corporate";
        options.Integrations.SignIn["Corporate"] = new SignInProvider
        {
            Enabled = true,
            Type = "Generic",
            Issuer = "https://sso.example.com"
        };

        var failure = FailureFrom(options, Secrets("signin-corporate-client-id", "signin-corporate-client-secret"));

        Assert.Contains("'Corporate', a Generic sign-in", failure);
    }

    // Why: a GitLab, Entra or Okta directory reads one group, and the Worker would refuse to start without it — the
    // last service up, so its refusal is the one found latest. Named here, against the setting that needs it.
    [TestMethod]
    [DataRow("GitLab", "its full path")]
    [DataRow("Entra", "its object id")]
    [DataRow("Okta", "its name")]
    public void ADirectoryWithNoGroup_IsRefused_SayingWhatTheGroupIs(string type, string expected)
    {
        var options = Valid();
        options.UserManagement.Mode = "DirectorySourced";
        options.Directory.Provider = "Corporate";
        options.Integrations.SignIn["Corporate"] = new SignInProvider
        {
            Enabled = true,
            Type = type,
            TenantId = "contoso",
            Url = "https://corporate.example"
        };

        var failure = FailureFrom(options, Secrets(
            "signin-corporate-client-id", "signin-corporate-client-secret", "gitlab-directory-token", "okta-directory-token"));

        Assert.Contains("platform:directory:group is empty", failure);
        Assert.Contains(expected, failure);
    }

    // Why: the name becomes two secrets' names, a configuration key and the callback's address; a space or a
    // colon would break one of them somewhere far from here.
    [TestMethod]
    public void ASignInNameThatCannotNameItsSecrets_IsRefused()
    {
        var options = Valid();
        options.Integrations.SignIn["corporate sso"] = new SignInProvider { Enabled = true };

        var failure = FailureFrom(options, Secrets("signin-corporate sso-client-id", "signin-corporate sso-client-secret"));

        Assert.Contains("platform:integrations:signIn:corporate sso is not a usable name", failure);
    }

    // Why: all failures at once. Fixing a contract one restart at a time — where each restart brings up
    // Postgres, Redis and Temporal before it tells you the next thing that is wrong — is the difference
    // between a minute and a morning.
    [TestMethod]
    public void EveryFailureIsReportedTogether()
    {
        var options = Valid();
        options.UserManagement.Mode = "Whatever";
        options.UserManagement.BootstrapAdmin.Email = "";
        options.Directory.SyncInterval = TimeSpan.Zero;
        options.Directory.Deprovisioning.MaxRatio = 0;

        var failure = FailureFrom(options, Secrets());

        Assert.Contains("platform:userManagement:mode", failure);
        Assert.Contains("platform:userManagement:bootstrapAdmin:email", failure);
        Assert.Contains("platform:directory:syncInterval", failure);
        Assert.Contains("platform:directory:deprovisioning:maxRatio", failure);
    }

    // Why: the mode is forwarded to four services as a string, and each of them falls back to its own default
    // on a value it cannot parse. They would not have to fall back to the *same* default — which is the exact
    // disagreement the shared setting exists to prevent, arrived at by a typo.
    [TestMethod]
    public void AModeNobodyCanParseIsRefusedRatherThanForwarded()
    {
        var options = Valid();
        options.UserManagement.Mode = "directory";

        var failure = FailureFrom(options, Secrets());

        Assert.Contains("SelfManaged", failure);
        Assert.Contains("DirectorySourced", failure);
    }

    // Why: casing is the likeliest way to write it, and refusing it would be pedantry — .NET's configuration
    // binder is case-insensitive everywhere else, and the value is parsed as an enum at the far end.
    [TestMethod]
    public void ModeMatchingIsCaseInsensitive()
    {
        var options = Valid();
        options.UserManagement.Mode = "selfmanaged";

        PlatformConfigurationValidator.Validate(options, Secrets());
    }

    // Why: the guard's own numbers can disable it. A ratio above 1 can never be exceeded, so the ratio limb
    // stops being a limit at all — and it fails open, permitting exactly the mass archival the guard exists
    // to refuse.
    [TestMethod]
    public void GuardThresholdsThatWouldDisableTheGuardAreRefused()
    {
        var options = Valid();
        options.Directory.Deprovisioning.MaxRatio = 1.5;

        Assert.Contains("maxRatio", FailureFrom(options, Secrets()));

        var negative = Valid();
        negative.Directory.Deprovisioning.MaxAbsolute = -1;

        Assert.Contains("maxAbsolute", FailureFrom(negative, Secrets()));
    }

    // ── AI tools ──

    // Why: Identity refuses it too, but by its own setting's name, which the operator never wrote.
    [TestMethod]
    [DataRow("/callback")]
    [DataRow("http://tool.example.org/callback")]
    [DataRow("https://tool.example.org/callback#done")]
    [DataRow("editor://tool/callback")]
    public void AnAddressNoAiToolCouldReturnTo_IsRefusedByTheNameTheOperatorWrote(string address)
    {
        var options = Valid();
        options.Mcp.RedirectUris = [address];

        Assert.Contains("platform:mcp:redirectUris", FailureFrom(options, Secrets()));
    }

    // ── Installation credentials ──

    // Why: declaring a credential is what makes its secret required, so the refusal names the entry and the command
    // that sets the secret — not a parameter that failed to resolve somewhere in the graph.
    [TestMethod]
    public void DeclaringACredentialWithoutItsSecret_NamesTheSecretAndHowToSetIt()
    {
        var options = Valid();
        options.Integrations.Credentials["github"] = new InstallationCredential { Type = "GitHubApp", AppId = "42" };

        var failure = FailureFrom(options, Secrets());

        Assert.Contains("platform:integrations:credentials:github", failure);
        Assert.Contains("aspire secret set Parameters:credential-github-secret", failure);
    }

    // Why: the name is part of a secret's name and of the credential's own, <namespace>/<name>; one the platform
    // could not name it by would fail far from here, on the Orchestrator's first start.
    [TestMethod]
    [DataRow("GitHub")]
    [DataRow("1st")]
    [DataRow("git_hub")]
    public void ACredentialNameThePlatformCannotNameItBy_IsRefused(string name)
    {
        var options = Valid();
        options.Integrations.Credentials[name] = new InstallationCredential();

        Assert.Contains("is not a usable name", FailureFrom(options, Secrets(PlatformSecretsName(name))));
    }

    // Why: the namespace is the first half of the credential's name; one the Portal would refuse as a namespace fails the
    // Orchestrator's start instead, after the chart has rolled out.
    [TestMethod]
    [DataRow("Platform")]
    [DataRow("9lives")]
    [DataRow("team-")]
    public void ACredentialNamespaceThePlatformCannotNameItIn_IsRefused(string ns)
    {
        var options = Valid();
        options.Integrations.Credentials["github"] = new InstallationCredential { Namespace = ns };

        Assert.Contains("is not a usable namespace", FailureFrom(options, Secrets("credential-github-secret")));
    }

    [TestMethod]
    public void ASourceAccessUseForAnUnknownTypeOfSource_IsRefused()
    {
        var options = Valid();
        options.Integrations.Credentials["registry"] = new InstallationCredential
        {
            Uses = { SourceAccess = { ["Svn"] = ["svn://acme"] } }
        };

        Assert.Contains("Git or Oci", FailureFrom(options, Secrets("credential-registry-secret")));
    }

    private static string PlatformSecretsName(string name) => $"credential-{name.ToLowerInvariant()}-secret";
}
