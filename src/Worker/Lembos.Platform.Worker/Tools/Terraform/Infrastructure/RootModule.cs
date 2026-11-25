using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// Where a step's target is, and what it is pointed at.
/// </summary>
/// <param name="EmulatorUrl">Set only for an emulator; its presence is what changes the render.</param>
public sealed record TargetConnection(
    string? EmulatorUrl,
    bool UsePathStyle,
    string Region)
{
    public bool IsEmulated => EmulatorUrl is not null;
}

/// <summary>
/// Writes the root module a tool step executes: a provider block per configuration the module needs, the backend,
/// the call into the fetched module, the variables, and the outputs.
/// </summary>
/// <remarks>
/// <b>This exists because the modules deliberately configure no provider and no backend.</b> A published module
/// configures no provider and declares no backend. That is precisely what lets the same module run against an emulator
/// locally and against a real account elsewhere. Someone has to supply both, per step, and the worker does.
/// <para>
/// It also means that an emulator needs no support in any module. The endpoint block and the checks it turns off are
/// written here, from one field on the connection, and a module never learns which one it is talking to.
/// </para>
/// </remarks>
internal static partial class RootModule
{
    /// <summary>Writes the whole root module into <paramref name="directory"/>.</summary>
    /// <param name="modulePath">
    /// Where the fetched module sits, relative to the root. It is a path rather than a registry address, because the
    /// artifact has already been resolved and verified by the time this runs. Resolving it again here would let
    /// Terraform fetch something other than what was checked.
    /// </param>
    /// <param name="providers">
    /// The blocks the step's sessions were written for, and whether the module is handed them.
    /// </param>
    /// <param name="state">Where the work keeps its state, which decides the backend the root module declares.</param>
    public static async Task WriteAsync(
        string directory,
        string modulePath,
        ProviderSetup providers,
        StateBackend state,
        IReadOnlyDictionary<string, JsonElement> variables,
        IReadOnlyList<string> outputNames,
        IReadOnlyList<ModuleImport> imports,
        CancellationToken ct = default)
    {
        System.IO.Directory.CreateDirectory(directory);

        if (imports.Count > 0)
            await File.WriteAllTextAsync(Path.Combine(directory, "imports.tf"), Imports(imports), ct);

        await File.WriteAllTextAsync(
            Path.Combine(directory, "provider.tf"), Providers(providers.Blocks), ct);
        await File.WriteAllTextAsync(
            Path.Combine(directory, "backend.tf"), Backend(state), ct);
        await File.WriteAllTextAsync(
            Path.Combine(directory, "main.tf"),
            ModuleCall(modulePath, variables.Keys, providers.PassesProviders ? providers.Blocks : []), ct);
        await File.WriteAllTextAsync(
            Path.Combine(directory, "outputs.tf"), Outputs(outputNames), ct);
        await File.WriteAllTextAsync(
            Path.Combine(directory, "terraform.tfvars.json"), Variables(variables), ct);
    }

    /// <summary>
    /// An <c>import</c> block for each resource a person adopted (ADR012). Terraform and OpenTofu from 1.5 plan an
    /// import like any change, so the plan shows it, approval agrees to it and the apply brings the resource under the
    /// state.
    /// </summary>
    /// <remarks>
    /// The address is one Terraform itself named when it found the resource standing outside its state, so it is
    /// written as an address, and checked to be one. The ID is written as a string, escaped so that nothing in it is
    /// read as an interpolation.
    /// </remarks>
    internal static string Imports(IReadOnlyList<ModuleImport> imports)
    {
        var writer = new StringBuilder();

        foreach (var import in imports)
        {
            if (!ResourceAddress().IsMatch(import.Address))
                throw new InvalidOperationException($"'{import.Address}' is not a resource address to import into.");

            writer.AppendLine("import {");
            writer.AppendLine($"  to = {import.Address}");
            writer.AppendLine($"  id = {HclString(import.Id)}");
            writer.AppendLine("}");
            writer.AppendLine();
        }

        return writer.ToString();
    }

    private static string HclString(string value)
    {
        var escaped = new StringBuilder(value.Length + 2).Append('"');

        foreach (var character in value)
        {
            escaped.Append(character switch
            {
                '\\' => @"\\",
                '"' => "\\\"",
                '\n' => @"\n",
                '\r' => @"\r",
                _ => character.ToString()
            });
        }

        // Terraform reads ${ and %{ in a string as a template; doubled, they are the characters themselves.
        return escaped.Append('"').ToString().Replace("${", "$${").Replace("%{", "%%{");
    }

    /// <summary>A managed resource's address, inside any modules, with an index on each part where it has one.</summary>
    [GeneratedRegex(@"^(module\.[A-Za-z_][A-Za-z0-9_-]*(\[[^\]\r\n]+\])?\.)*[A-Za-z_][A-Za-z0-9_-]*\.[A-Za-z_][A-Za-z0-9_-]*(\[[^\]\r\n]+\])?$")]
    private static partial Regex ResourceAddress();

    /// <summary>The backend config values, passed on the command line rather than written into the file.</summary>
    /// <remarks>
    /// The block is left empty and filled through <c>-backend-config</c>, because the place differs per instance while
    /// the file is the same for all of them. Also, a key written into a committed file is the classic way that two
    /// environments end up sharing one state. None of these values is a secret, because a saved plan keeps what is
    /// given here. The platform's own backend reads its access from the environment instead
    /// (<see cref="StateEnvironment"/>).
    /// </remarks>
    /// <param name="providers">
    /// Where the state's credentials were written, read as its provider block reads them.
    /// </param>
    public static IReadOnlyList<string> BackendConfig(
        StateBackend state, TargetConnection? connection, ProviderSetup providers) =>
        state switch
        {
            S3StateBackend s3 => S3Config(s3, connection, providers),
            KubernetesStateBackend kubernetes =>
            [
                $"secret_suffix={kubernetes.SecretSuffix}",
                $"namespace={kubernetes.Namespace}",
                $"config_path={providers.StateKubeconfig?.Replace('\\', '/')
                               ?? throw new InvalidOperationException("State in a cluster is reached with that cluster's session.")}"
            ],
            AzureRmStateBackend azure => AzureRmConfig(azure, providers.StateAzure
                ?? throw new InvalidOperationException("State in Azure is reached with its subscription's session.")),
            GcsStateBackend gcs => GcsConfig(gcs),
            _ => []
        };

    /// <summary>
    /// What the platform's own backend is told through the environment: where the state is, and the access the step was
    /// handed.
    /// </summary>
    /// <remarks>
    /// It uses the environment rather than <c>-backend-config</c>, because a saved plan keeps what the command line
    /// gave the backend, and only that. On the command line, the access would be written into the plan file, which
    /// outlives the step it was issued for.
    /// </remarks>
    public static IReadOnlyDictionary<string, string> StateEnvironment(Uri address, string username, string password) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TF_HTTP_ADDRESS"] = address.AbsoluteUri,
            ["TF_HTTP_LOCK_ADDRESS"] = address.AbsoluteUri,
            ["TF_HTTP_UNLOCK_ADDRESS"] = address.AbsoluteUri,
            ["TF_HTTP_USERNAME"] = username,
            ["TF_HTTP_PASSWORD"] = password
        };

    private static List<string> S3Config(S3StateBackend backend, TargetConnection? connection, ProviderSetup providers)
    {
        var config = new List<string>
        {
            $"bucket={backend.BucketName}",
            $"key={backend.Key}",
            $"region={backend.Region}"
        };

        if (providers.StateProfile is { } profile)
        {
            config.Add($"shared_credentials_files=[\"{providers.CredentialsFile.Replace('\\', '/')}\"]");
            config.Add($"profile={profile}");
        }

        config.Add(backend.Lock switch
        {
            DynamoTableStateLock table => $"dynamodb_table={table.Table}",
            _ => "use_lockfile=true"
        });

        if (connection?.IsEmulated == true)
        {
            // The backend has its own endpoint settings and does not inherit the provider's, so a step
            // against an emulator whose backend was left alone would keep its state in real S3.
            config.Add($"endpoints={{s3=\"{connection.EmulatorUrl}\",dynamodb=\"{connection.EmulatorUrl}\"}}");
            config.Add("use_path_style=true");
            config.Add("skip_credentials_validation=true");
            config.Add("skip_metadata_api_check=true");
            config.Add("skip_region_validation=true");
            config.Add("skip_requesting_account_id=true");
        }

        return config;
    }

    /// <summary>
    /// The settings that reach the state blob with an Entra token, signed in the way the subscription's provider blocks
    /// are. They never use a storage account key, which would outlive the run (ADR011). The Azure CLI is turned off, so
    /// a worker with a CLI session never signs in as somebody else.
    /// </summary>
    private static List<string> AzureRmConfig(AzureRmStateBackend backend, AzureStateSignIn signIn)
    {
        var config = new List<string>
        {
            $"storage_account_name={backend.StorageAccount}",
            $"container_name={backend.Container}",
            $"key={backend.Key}",
            $"subscription_id={backend.SubscriptionId}",
            $"environment={backend.Cloud}",
            "use_azuread_auth=true",
            "use_cli=false"
        };

        if (signIn.TenantId is { } tenant)
            config.Add($"tenant_id={tenant}");

        if (signIn.ClientId is { } client)
            config.Add($"client_id={client}");

        config.Add(signIn switch
        {
            { SecretFile: { } secret } => $"client_secret_file_path={secret.Replace('\\', '/')}",
            { OnAksWorkloadIdentity: true } => "use_aks_workload_identity=true",
            _ => "use_msi=true"
        });

        return config;
    }

    /// <summary>
    /// The settings that reach the state object in the project's storage. They name the storage endpoint when it is not
    /// Google's own: an emulator's, or a sovereign universe's. They hold no token, because a saved plan keeps what is
    /// given here. So the minted token reaches the backend through the environment
    /// (<see cref="ProviderSetup.Environment"/>), and the worker's own identity needs no token.
    /// </summary>
    private static List<string> GcsConfig(GcsStateBackend backend)
    {
        var config = new List<string> { $"bucket={backend.BucketName}", $"prefix={backend.Prefix}" };

        if (backend.Bucket.CustomEndpoint is { } endpoint)
            config.Add($"storage_custom_endpoint={endpoint}");

        return config;
    }

    private static string Providers(IReadOnlyList<ProviderBlock> blocks)
    {
        var writer = new StringBuilder();

        writer.AppendLine("# Generated per step. The module this calls configures no provider, which is what lets it run");
        writer.AppendLine("# against an emulator here and a real account elsewhere. Each block reads its own session's file.");

        // A provider that is not HashiCorp's is said by its source, or the root's block would be read as hashicorp/<name>
        // and configure a provider the module does not use. No version: the module's own constraint decides.
        var sourced = blocks.Where(block => block.Source is not null).DistinctBy(block => block.LocalName).ToList();

        if (sourced.Count > 0)
        {
            writer.AppendLine();
            writer.AppendLine("terraform {");
            writer.AppendLine("  required_providers {");

            foreach (var block in sourced)
                writer.AppendLine($"    {block.LocalName} = {{ source = \"{block.Source}\" }}");

            writer.AppendLine("  }");
            writer.AppendLine("}");
        }

        foreach (var block in blocks)
            writer.AppendLine().Append(block.Render());

        return writer.ToString();
    }

    /// <summary>
    /// The backend, empty on purpose. Where the state sits differs per instance, and it arrives through
    /// <c>-backend-config</c> or the environment. So this file is identical for every instance on one backend, and a
    /// state key can never be committed.
    /// </summary>
    private static string Backend(StateBackend state)
    {
        var backend = state switch
        {
            S3StateBackend => "s3",
            KubernetesStateBackend => "kubernetes",
            AzureRmStateBackend => "azurerm",
            GcsStateBackend => "gcs",
            _ => "http"
        };

        return $$"""
            # Empty on purpose: where this instance's state sits arrives through -backend-config or the environment, so
            # this file is identical for every instance and a state key can never be committed into one.
            terraform {
              backend "{{backend}}" {}
            }

            """;
    }

    /// <param name="passed">
    /// The configurations the module is handed by name. It is handed all of them, because naming any one cancels the
    /// inheritance of the rest, and an aliased one is never inherited. When the list is empty, the module keeps its
    /// parent's default configurations.
    /// </param>
    private static string ModuleCall(string modulePath, IEnumerable<string> variableNames, IReadOnlyList<ProviderBlock> passed)
    {
        var writer = new StringBuilder();

        writer.AppendLine("# One call into the module that was fetched and verified before this was written.");
        writer.AppendLine("# A local path rather than a registry address: re-resolving here would let Terraform");
        writer.AppendLine("# fetch something other than the artifact whose digest was checked.");
        writer.AppendLine("module \"this\" {");
        writer.AppendLine($"  source = \"{modulePath.Replace('\\', '/')}\"");
        writer.AppendLine();

        if (passed.Count > 0)
        {
            writer.AppendLine("  providers = {");

            foreach (var block in passed)
                writer.AppendLine($"    {block.Reference} = {block.Reference}");

            writer.AppendLine("  }");
            writer.AppendLine();
        }

        foreach (var name in variableNames.Order(StringComparer.Ordinal))
            writer.AppendLine($"  {name} = var.{name}");

        writer.AppendLine("}");
        writer.AppendLine();

        // Declared here rather than in a separate file: every variable exists only to be forwarded, so
        // splitting them would mean reading two files to see one hand-off.
        foreach (var name in variableNames.Order(StringComparer.Ordinal))
        {
            writer.AppendLine($"variable \"{name}\" {{");
            writer.AppendLine("  type    = any");
            writer.AppendLine("  default = null");
            writer.AppendLine("}");
            writer.AppendLine();
        }

        return writer.ToString();
    }

    /// <summary>
    /// Re-exports what the module emits, so <c>terraform output</c> reports it at the root.
    /// </summary>
    /// <remarks>
    /// The blueprint's outputs schema decides the outputs, not whatever the module happens to declare. An output that
    /// the schema promises and the module does not emit fails here, at the root. It does not arrive as a completed
    /// provisioning that is missing a value its consumers read.
    /// </remarks>
    private static string Outputs(IReadOnlyList<string> outputNames)
    {
        var writer = new StringBuilder();

        foreach (var name in outputNames.Order(StringComparer.Ordinal))
        {
            writer.AppendLine($"output \"{name}\" {{");
            writer.AppendLine($"  value     = module.this.{name}");
            // The schema cannot say which outputs are secret, and a group's outputs are read back through
            // the API, so nothing is marked sensitive here: a module that returns a credential returns a
            // reference to one instead, which is the contract the published modules already follow.
            writer.AppendLine("  sensitive = false");
            writer.AppendLine("}");
            writer.AppendLine();
        }

        return writer.ToString();
    }

    private static string Variables(IReadOnlyDictionary<string, JsonElement> variables) =>
        JsonSerializer.Serialize(variables, new JsonSerializerOptions { WriteIndented = true });
}
