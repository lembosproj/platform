using System.Text;
using Lembos.Core;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// The provider blocks that a step's root module writes, and what the backend and the tool read beside them.
/// </summary>
/// <param name="StateProfile">
/// The section of the credentials file that an S3 backend reads, or null for an ambient identity.
/// </param>
/// <param name="StateKubeconfig">The kubeconfig a Kubernetes backend reads; null for state kept anywhere else.</param>
/// <param name="Environment">
/// What the tool runs with: where a provider is told to look. It holds no secret except the token that reads state in
/// Cloud Storage. A saved plan would keep that token if the backend were given it any other way.
/// </param>
/// <param name="StateAzure">How an <c>azurerm</c> backend signs in; null for state kept anywhere else.</param>
internal sealed record ProviderSetup(
    IReadOnlyList<ProviderBlock> Blocks,
    bool PassesProviders,
    string? StateProfile,
    string CredentialsFile,
    IReadOnlyDictionary<string, string> Environment,
    string? StateKubeconfig = null,
    AzureStateSignIn? StateAzure = null);

/// <summary>How an <c>azurerm</c> backend signs in, as its subscription's provider blocks do.</summary>
/// <param name="SecretFile">
/// The service principal's secret: the file that its provider blocks read. It is null for a managed identity.
/// </param>
/// <param name="OnAksWorkloadIdentity">
/// For a managed identity: whether the worker reaches it through AKS's federation.
/// </param>
internal sealed record AzureStateSignIn(string? TenantId, string? ClientId, string? SecretFile, bool OnAksWorkloadIdentity);

/// <summary>
/// Turns the sessions that a step's targets issued into files in the step's own directory, and into the provider blocks
/// that read them (ADR011). It writes one block per provider configuration that the work recorded.
/// </summary>
/// <remarks>
/// <b>Every secret is a 0600 file, never an environment variable the tool inherits.</b> With two AWS accounts, a key in
/// the environment would be every block's fallback. So a block that is missing its profile would reach the wrong
/// account, and nothing would say so. A profile per target, named in each block and in the backend, leaves no fallback
/// to take. Nothing secret reaches a <c>.tf</c> file, <c>terraform.tfvars.json</c> or a <c>TF_VAR_*</c>, because a
/// saved plan and its JSON carry variable values, and the JSON goes to policy. The one exception is the token that
/// reads state in Cloud Storage. The <c>gcs</c> backend takes it from the environment or from its settings, and a saved
/// plan keeps those settings.
/// <para>
/// The directory is the step's own, rebuilt per activity, so a credential lives exactly as long as the step it was
/// issued for.
/// </para>
/// </remarks>
internal static class ProviderWorkspace
{
    public static ProviderSetup Write(
        string secretsDirectory,
        ModuleWorkContext context,
        IReadOnlyDictionary<Guid, IssuedSession> sessions)
    {
        Directory.CreateDirectory(secretsDirectory);

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(secretsDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var credentialsFile = Path.Combine(secretsDirectory, "aws-credentials");
        var profiles = WriteAwsProfiles(credentialsFile, sessions);
        var kubeconfigs = new Dictionary<Guid, string>();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        var providers = context.Providers ?? [];
        List<ProviderBlock> blocks = [];

        foreach (var provider in providers)
        {
            var session = sessions[provider.TargetId];

            blocks.Add(provider.LocalName switch
            {
                "aws" => Aws(provider, Matching<AwsSession>(provider, session)),
                "kubernetes" => new KubernetesProviderBlock(
                    provider.Alias, KubeConfig(provider, Matching<ClusterSession>(provider, session))),
                "helm" => Helm(provider, KubeConfig(provider, Matching<ClusterSession>(provider, session))),
                "cloudflare" => new CloudflareProviderBlock(
                    provider.Alias, CloudflareToken(provider.TargetId, Matching<CloudflareSession>(provider, session))),
                "azurerm" or "azapi" or "azuread" => Azure(provider, session),
                "google" or "google-beta" => Google(provider, session),
                _ => throw new NotSupportedException(
                    $"This step's module needs {provider}, and this worker writes no {provider.LocalName} provider yet.")
            });
        }

        // The token state in Cloud Storage is read with reaches the backend through the environment, as the platform's own
        // state's access does: a saved plan keeps what -backend-config gave the backend. A google block with no token of its
        // own would read it too, so a block signed in as this worker's own identity cannot share the step.
        if (context is { State: GcsStateBackend, TargetId: { } stateProject } && sessions[stateProject] is GcpTokenSession stateToken)
        {
            if (blocks.OfType<GoogleProviderBlock>().FirstOrDefault(block => block.TokenFile is null) is { } ambient)
            {
                throw new NotSupportedException(
                    $"This step keeps its state in Cloud Storage with a token minted for its project, and its {ambient.Reference} "
                    + "provider signs in as this worker's own identity, which would read that token instead of its own. Reach "
                    + "both projects with minted tokens, or both as this worker's identity.");
            }

            environment[GoogleTokenVariable] = stateToken.AccessToken;
        }

        // A module never read names no provider, and is given its target's account as before modules were read.
        if (providers.Count == 0 && context.TargetId is { } runsUnder && sessions[runsUnder] is AwsSession own)
        {
            blocks.Add(new AwsProviderBlock(
                null, context.Connection?.Region ?? AwsClients.CommercialRegion, profiles.GetValueOrDefault(runsUnder),
                credentialsFile, own.EmulatorUrl, own.UsePathStyle, context.Mark?.Tags));
        }

        return new ProviderSetup(
            blocks,
            PassesProviders: providers.Count > 0,
            context.TargetId is { } stateTarget ? profiles.GetValueOrDefault(stateTarget) : null,
            credentialsFile,
            environment,
            context is { State: KubernetesStateBackend, TargetId: { } cluster }
                ? Kubeconfig(cluster, sessions[cluster])
                : null,
            context is { State: AzureRmStateBackend, TargetId: { } subscription }
                ? AzureState(subscription, sessions[subscription])
                : null);

        AwsProviderBlock Aws(ToolProvider provider, AwsSession session) =>
            new(provider.Alias,
                provider.Region ?? context.Connection?.Region ?? session.DefaultRegion ?? AwsClients.CommercialRegion,
                profiles.GetValueOrDefault(provider.TargetId),
                credentialsFile,
                session.EmulatorUrl,
                session.UsePathStyle,
                context.Mark?.Tags);

        string KubeConfig(ToolProvider provider, IssuedSession session) => Kubeconfig(provider.TargetId, session);

        string Kubeconfig(Guid targetId, IssuedSession session)
        {
            if (kubeconfigs.TryGetValue(targetId, out var known))
                return known;

            var directory = Path.Combine(secretsDirectory, targetId.ToString("N"));
            Directory.CreateDirectory(directory);

            return kubeconfigs[targetId] = KubeSession.Write(directory, session)["KUBECONFIG"];
        }

        // A service principal by its secret's file, or the managed identity this worker carries, for its subscription.
        AzureProviderBlock Azure(ToolProvider provider, IssuedSession session)
        {
            var (place, tenant, client, secretFile) = session switch
            {
                AzureServicePrincipalSession principal => (
                    principal.Subscription, principal.TenantId, principal.ClientId,
                    SecretFile($"azure-{provider.TargetId:N}", principal.ClientSecret)),
                AzureAmbientSession ambient => (ambient.Subscription, ambient.TenantId, ambient.ClientId, (string?)null),
                _ => throw new InvalidOperationException(
                    $"This step gives {provider} a target whose session is {Article.Before(session.GetType().Name)}, which configures no "
                    + $"{provider.LocalName} provider.")
            };

            if (place is null)
                throw new InvalidOperationException($"This step gives {provider} a session that names no subscription.");

            if (provider.LocalName == "azuread" && place.EmulatorUrl is not null)
            {
                throw new NotSupportedException(
                    $"This step's module needs {provider}, and the emulator standing in for Azure emulates no Microsoft Graph.");
            }

            return new AzureProviderBlock(
                provider.LocalName, provider.Alias, place.SubscriptionId, place.Cloud, place.EmulatorUrl, tenant, client,
                secretFile, AzureWorkerIdentity.OnAks, context.Mark?.AzureTags);
        }

        // The same sign-in as the subscription's provider blocks, and the same secret file.
        AzureStateSignIn AzureState(Guid targetId, IssuedSession session) => session switch
        {
            AzureServicePrincipalSession principal => new AzureStateSignIn(
                principal.TenantId, principal.ClientId, SecretFile($"azure-{targetId:N}", principal.ClientSecret), false),
            AzureAmbientSession ambient => new AzureStateSignIn(ambient.TenantId, ambient.ClientId, null, AzureWorkerIdentity.OnAks),
            _ => throw new InvalidOperationException(
                $"State in Azure is kept in a subscription, and its target issued {Article.Before(session.GetType().Name)}, which signs nothing in to Azure.")
        };

        // The token the Orchestrator minted, by its file, or the worker's own Google identity, for the project; the region
        // is the one its entry pins, else the slot's.
        GoogleProviderBlock Google(ToolProvider provider, IssuedSession session)
        {
            var (place, tokenFile) = session switch
            {
                GcpTokenSession token => (token.Project, SecretFile($"gcp-{provider.TargetId:N}", token.AccessToken)),
                GcpAmbientSession ambient => (ambient.Project, (string?)null),
                _ => throw new InvalidOperationException(
                    $"This step gives {provider} a target whose session is {Article.Before(session.GetType().Name)}, which configures no "
                    + $"{provider.LocalName} provider.")
            };

            if (place is null)
                throw new InvalidOperationException($"This step gives {provider} a session that names no project.");

            return new GoogleProviderBlock(
                provider.LocalName, provider.Alias, place.ProjectId, provider.Region, place.UniverseDomain, place.EmulatorUrl,
                tokenFile, context.Mark?.GoogleLabels);
        }

        // One file per target, 0600 as every other secret here, so two accounts' blocks never read one token.
        string CloudflareToken(Guid targetId, CloudflareSession session) => SecretFile($"cloudflare-{targetId:N}", session.Token);

        // A secret as a 0600 file of its own in the step's directory, written once however many blocks read it.
        string SecretFile(string name, string secret)
        {
            var file = Path.Combine(secretsDirectory, name);

            if (File.Exists(file))
                return file;

            File.WriteAllText(file, secret);

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            return file;
        }

        // Helm is pointed through the environment, so only one cluster can be: two would have one silently win.
        HelmProviderBlock Helm(ToolProvider provider, string kubeconfig)
        {
            if (environment.TryGetValue("KUBE_CONFIG_PATH", out var chosen) && chosen != kubeconfig)
            {
                throw new NotSupportedException(
                    $"This step's module needs {provider} in a second cluster, and Helm is pointed at one cluster per step.");
            }

            environment["KUBE_CONFIG_PATH"] = kubeconfig;
            return new HelmProviderBlock(provider.Alias);
        }
    }

    /// <summary>Where the <c>gcs</c> backend, and a <c>google</c> block given no token, find an access token.</summary>
    internal const string GoogleTokenVariable = "GOOGLE_OAUTH_ACCESS_TOKEN";

    /// <summary>
    /// One profile per AWS session that issued keys, written 0600. An ambient identity issues no keys, and its block
    /// then reads what this worker runs as.
    /// </summary>
    private static IReadOnlyDictionary<Guid, string> WriteAwsProfiles(
        string credentialsFile,
        IReadOnlyDictionary<Guid, IssuedSession> sessions)
    {
        var profiles = new Dictionary<Guid, string>();
        var file = new StringBuilder();

        foreach (var (targetId, keys) in sessions.Select(pair => (pair.Key, (pair.Value as AwsSession)?.Keys)))
        {
            if (keys is null)
                continue;

            var profile = $"target-{targetId:N}";
            profiles[targetId] = profile;

            file.AppendLine($"[{profile}]");
            file.AppendLine($"aws_access_key_id = {keys.AccessKeyId}");
            file.AppendLine($"aws_secret_access_key = {keys.SecretAccessKey}");

            if (keys.SessionToken is { } token)
                file.AppendLine($"aws_session_token = {token}");

            file.AppendLine();
        }

        if (profiles.Count == 0)
            return profiles;

        File.WriteAllText(credentialsFile, file.ToString());

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(credentialsFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        return profiles;
    }

    /// <summary>The session, refused when it does not configure the provider that the module names.</summary>
    private static TSession Matching<TSession>(ToolProvider provider, IssuedSession session)
        where TSession : IssuedSession =>
        session as TSession
        ?? throw new InvalidOperationException(
            $"This step gives {provider} a target whose session is {Article.Before(session.GetType().Name)}, which configures no "
            + $"{provider.LocalName} provider.");
}
