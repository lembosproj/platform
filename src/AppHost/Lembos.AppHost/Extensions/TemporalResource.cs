using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Temporalio.Api.WorkflowService.V1;
using Temporalio.Client;

namespace Lembos.AppHost.Extensions;

/// <summary>The Temporal server, as a resource a service can take a reference to.</summary>
/// <remarks>
/// It carries a connection string, so <c>WithReference</c> injects <c>ConnectionStrings__temporal</c>: the
/// <c>host:port</c> a Temporal client dials. A plain <c>ContainerResource</c> would inject nothing.
/// </remarks>
public sealed class TemporalServerResource(string name) : ContainerResource(name), IResourceWithConnectionString
{
    internal const string GrpcEndpointName = "grpc";

    private EndpointReference GrpcEndpoint => new(this, GrpcEndpointName);

    /// <summary>
    /// <c>host:port</c> rather than a URI: the Temporal SDK's target is a gRPC address, not a URL, and
    /// handing it a scheme is a connection failure at first use.
    /// </summary>
    public ReferenceExpression ConnectionStringExpression =>
        ReferenceExpression.Create(
            $"{GrpcEndpoint.Property(EndpointProperty.Host)}:{GrpcEndpoint.Property(EndpointProperty.Port)}");
}

/// <summary>The material Temporal's mutual TLS is made of, as the parameters the setup tool keeps it in.</summary>
/// <remarks>
/// The same shape the chart hands its own Temporal (ADR009): the frontend presents the server certificate and
/// accepts only callers whose certificate chains to the CA, so a client the setup tool did not issue for is
/// refused before it can start, signal or terminate a workflow.
/// </remarks>
public sealed record TemporalTls(
    IResourceBuilder<ParameterResource> CaCertificate,
    IResourceBuilder<ParameterResource> ServerCertificate,
    IResourceBuilder<ParameterResource> ServerPrivateKey,
    IResourceBuilder<ParameterResource> ClientCertificate,
    IResourceBuilder<ParameterResource> ClientPrivateKey)
{
    /// <summary>The name the frontend's certificate is checked against by whatever dials the container.</summary>
    internal const string ServerName = "temporal";

    /// <summary>Where the server's three files are placed in its container.</summary>
    internal const string Directory = "/etc/temporal/tls";

    internal async Task<TlsOptions> ClientOptionsAsync(CancellationToken cancellationToken) => new()
    {
        ServerRootCACert = Encoding.ASCII.GetBytes(await Value(CaCertificate, cancellationToken)),
        ClientCert = Encoding.ASCII.GetBytes(await Value(ClientCertificate, cancellationToken)),
        ClientPrivateKey = Encoding.ASCII.GetBytes(await Value(ClientPrivateKey, cancellationToken))
    };

    internal static async Task<string> Value(IResourceBuilder<ParameterResource> parameter, CancellationToken cancellationToken) =>
        await parameter.Resource.GetValueAsync(cancellationToken)
        ?? throw new InvalidOperationException($"The {parameter.Resource.Name} parameter has no value; the setup tool makes it.");
}

/// <summary>Runs Temporal against the app host's own Postgres, plus its web UI.</summary>
/// <remarks>
/// Written here rather than taken from <c>InfinityFlow.Aspire.Temporal</c>, which wraps the CLI dev server: SQLite
/// only, with no way to point it at a database. Workflow history is the durable record that cross-service
/// synchronization depends on (ADR007), so it must survive a container restart.
/// </remarks>
public static class TemporalResourceExtensions
{
    private const string ServerImage = "temporalio/auto-setup";
    private const string ServerTag = "1.29";
    private const string UiImage = "temporalio/ui";
    private const string UiTag = "2.53.1";

    private const int GrpcPort = 7233;

    /// <summary>The namespace auto-setup registers, and the one every worker in this platform serves.</summary>
    private const string DefaultNamespace = "default";
    private const int UiPort = 8080;

    extension(IDistributedApplicationBuilder builder)
    {
        public IResourceBuilder<TemporalServerResource> AddTemporal(string name, TemporalTls tls)
        {
            var resource = new TemporalServerResource(name);

            return builder.AddResource(resource)
                .WithImage(ServerImage, ServerTag)
                .WithIconName("Flow", IconVariant.Regular)
                .WithEndpoint(targetPort: GrpcPort, name: TemporalServerResource.GrpcEndpointName, scheme: "tcp")
                .WithDynamicConfig(builder.AppHostDirectory)
                .WithMutualTls(tls)
                .WithDefaultNamespaceHealthCheck(resource, tls);
        }
    }

    extension(IResourceBuilder<TemporalServerResource> builder)
    {
        public IResourceBuilder<TemporalServerResource> WithReference(
            IResourceBuilder<PostgresServerResource> postgres) => builder
                .WithEnvironment("DB", "postgres12")
                .WithEnvironment("POSTGRES_SEEDS", postgres.Resource.Name)
                .WithEnvironment("DB_PORT", "5432")
                .WithEnvironment("POSTGRES_USER", "postgres")
                .WithEnvironment("POSTGRES_PWD", postgres.Resource.PasswordParameter)
                // Separate schemas for history and visibility, which is how Temporal expects Postgres to be
                // laid out; auto-setup creates both.
                .WithEnvironment("DBNAME", "temporal")
                .WithEnvironment("VISIBILITY_DBNAME", "temporal_visibility")
                // No Elasticsearch. Advanced visibility on Postgres is enough to find a workflow by id or
                // type, which is all the sync flows need, and an Elasticsearch container is not worth it.
                .WithEnvironment("ENABLE_ES", "false");


        /// <summary>Mounts the dynamic configuration the server reads its feature flags from.</summary>
        /// <remarks>
        /// Every flag this platform needs is in the dynamic configuration, and every one defaults to <b>off</b>. So
        /// an absent file means the features are off. Today it turns on worker heartbeating, which is what lists a
        /// running worker in the web UI and in <c>temporal worker list</c>.
        /// </remarks>
        private IResourceBuilder<TemporalServerResource> WithDynamicConfig(string appHostDirectory) => builder
            .WithBindMount(
                // From the project directory rather than the build output. The file is configuration for a
                // container, not content for an assembly, and copying it would put the copy a step behind
                // every edit.
                Path.Combine(appHostDirectory, "dynamicconfig"),
                "/etc/temporal/config/dynamicconfig",
                isReadOnly: true)
            // Absolute, matching the default this replaces. The image's template accepts a relative path too
            // and resolves it against a directory stated nowhere near here, which is one indirection more
            // than a path that says where it points.
            .WithEnvironment("DYNAMIC_CONFIG_FILE_PATH", "/etc/temporal/config/dynamicconfig/development.yaml");

        /// <summary>
        /// Requires every caller of the frontend to present a certificate the setup tool issued, as the chart's
        /// Temporal does.
        /// </summary>
        /// <remarks>
        /// One certificate serves the frontend and the internode listeners. The server's own system worker presents
        /// it when it calls the frontend, so it carries client authentication as well. The image's own setup steps
        /// and the namespace check below must pass the same requirement, so the <c>temporal</c> CLI is pointed at the
        /// same files.
        /// <para>
        /// Files rather than the image's <c>_DATA</c> variables, which expect the PEM base64-encoded a second
        /// time; the parameters hold it as the chart's Secrets do.
        /// </para>
        /// </remarks>
        private IResourceBuilder<TemporalServerResource> WithMutualTls(TemporalTls tls)
        {
            const string ca = $"{TemporalTls.Directory}/ca.crt";
            const string certificate = $"{TemporalTls.Directory}/tls.crt";
            const string key = $"{TemporalTls.Directory}/tls.key";

            return builder
                .WithContainerFiles(TemporalTls.Directory, async (_, cancellationToken) =>
                [
                    new ContainerFile { Name = "ca.crt", Contents = await TemporalTls.Value(tls.CaCertificate, cancellationToken) },
                    new ContainerFile { Name = "tls.crt", Contents = await TemporalTls.Value(tls.ServerCertificate, cancellationToken) },
                    new ContainerFile { Name = "tls.key", Contents = await TemporalTls.Value(tls.ServerPrivateKey, cancellationToken) }
                ])
                .WithEnvironment("TEMPORAL_TLS_REQUIRE_CLIENT_AUTH", "true")
                .WithEnvironment("TEMPORAL_TLS_SERVER_CA_CERT", ca)
                .WithEnvironment("TEMPORAL_TLS_SERVER_CERT", certificate)
                .WithEnvironment("TEMPORAL_TLS_SERVER_KEY", key)
                .WithEnvironment("TEMPORAL_TLS_FRONTEND_CERT", certificate)
                .WithEnvironment("TEMPORAL_TLS_FRONTEND_KEY", key)
                // Both client-CA slots, because the image's template lists the second whenever the first is set
                // and an empty path is a file that cannot be read.
                .WithEnvironment("TEMPORAL_TLS_CLIENT1_CA_CERT", ca)
                .WithEnvironment("TEMPORAL_TLS_CLIENT2_CA_CERT", ca)
                .WithEnvironment("TEMPORAL_TLS_INTERNODE_SERVER_NAME", TemporalTls.ServerName)
                .WithEnvironment("TEMPORAL_TLS_FRONTEND_SERVER_NAME", TemporalTls.ServerName)
                .WithEnvironment("TEMPORAL_TLS", "true")
                .WithEnvironment("TEMPORAL_TLS_SERVER_CA_CERT_PATH", ca)
                .WithEnvironment("TEMPORAL_TLS_CLIENT_CERT_PATH", certificate)
                .WithEnvironment("TEMPORAL_TLS_CLIENT_KEY_PATH", key)
                .WithEnvironment("TEMPORAL_TLS_SERVER_NAME", TemporalTls.ServerName);
        }

        /// <summary>Reports healthy only once the <c>default</c> namespace can be described.</summary>
        /// <remarks>
        /// Without it, <c>WaitFor(temporal)</c> means only that the container is running, and the auto-setup image
        /// then spends several seconds creating its schema and registering the namespace. A Worker that starts in
        /// that time fails with <c>Namespace default is not found</c> and exits, because an unhandled
        /// <c>BackgroundService</c> exception stops the host.
        /// <para>
        /// The check asks the question the Worker asks rather than probing the port, because the port opens well
        /// before the namespace exists.
        /// </para>
        /// </remarks>
        private IResourceBuilder<TemporalServerResource> WithDefaultNamespaceHealthCheck(
            TemporalServerResource resource,
            TemporalTls tls)
        {
            var key = $"{resource.Name}_default_namespace";

            builder.ApplicationBuilder.Services.AddHealthChecks().AddAsyncCheck(key, async cancellationToken =>
            {
                try
                {
                    var endpoint = resource.GetEndpoint(TemporalServerResource.GrpcEndpointName);

                    var client = await TemporalClient.ConnectAsync(
                        new TemporalClientConnectOptions($"{endpoint.Host}:{endpoint.Port}")
                        {
                            Namespace = DefaultNamespace,
                            Tls = await tls.ClientOptionsAsync(cancellationToken)
                        });

                    await client.Connection.WorkflowService.DescribeNamespaceAsync(
                        new DescribeNamespaceRequest { Namespace = DefaultNamespace });

                    return HealthCheckResult.Healthy();
                }
                catch (Exception exception)
                {
                    // Unhealthy rather than rethrown: every failure here — the port refusing, the namespace
                    // not registered yet — is the ordinary state of a server that has not finished starting,
                    // and the whole point is to keep waiting rather than to report a fault.
                    return HealthCheckResult.Unhealthy(
                        $"The Temporal '{DefaultNamespace}' namespace is not ready.", exception);
                }
            });

            return builder.WithHealthCheck(key);
        }

        /// <summary>The web UI. It calls the frontend like any other caller, with the platform's certificate.</summary>
        public IResourceBuilder<TemporalServerResource> WithUi(
            TemporalTls tls,
            Action<IResourceBuilder<ContainerResource>>? uiBuilder)
        {
            var temporalName = builder.Resource.Name;
            var ui = builder.ApplicationBuilder.AddContainer($"{temporalName}-ui", UiImage, UiTag)
                .WithIconName("WebAsset", IconVariant.Regular)
                .WithHttpEndpoint(targetPort: UiPort, name: "http")
                .WithEnvironment("TEMPORAL_ADDRESS", string.Create(null, $"{temporalName}:{GrpcPort}"))
                // Files, not the _DATA variables: the UI renders its environment into a YAML file, and a
                // multi-line PEM in it is a file the UI then cannot parse.
                .WithContainerFiles(TemporalTls.Directory, async (_, cancellationToken) =>
                [
                    new ContainerFile { Name = "ca.crt", Contents = await TemporalTls.Value(tls.CaCertificate, cancellationToken) },
                    new ContainerFile { Name = "tls.crt", Contents = await TemporalTls.Value(tls.ClientCertificate, cancellationToken) },
                    new ContainerFile { Name = "tls.key", Contents = await TemporalTls.Value(tls.ClientPrivateKey, cancellationToken) }
                ])
                .WithEnvironment("TEMPORAL_TLS_CA", $"{TemporalTls.Directory}/ca.crt")
                .WithEnvironment("TEMPORAL_TLS_CERT", $"{TemporalTls.Directory}/tls.crt")
                .WithEnvironment("TEMPORAL_TLS_KEY", $"{TemporalTls.Directory}/tls.key")
                .WithEnvironment("TEMPORAL_TLS_SERVER_NAME", TemporalTls.ServerName)
                .WithEnvironment("TEMPORAL_TLS_ENABLE_HOST_VERIFICATION", "true")
                .WithParentRelationship(builder)
                .WaitFor(builder);

            uiBuilder?.Invoke(ui);

            return builder;
        }
    }
}
