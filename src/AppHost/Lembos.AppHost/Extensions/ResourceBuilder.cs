using Aspire.Hosting.Dotnet;
using Lembos.AppHost.Secrets;

namespace Lembos.AppHost.Extensions;

public static class ResourceBuilder
{
    extension(IDistributedApplicationBuilder builder)
    {
        /// <summary>A secret parameter whose value <see cref="LocalSecrets"/> has already made exist.</summary>
        /// <remarks>
        /// Left out of the manifest and of MCP: the chart is how these reach a deployment, and an agent has no use
        /// for a key.
        /// </remarks>
        public IResourceBuilder<ParameterResource> AddSecretParameter(string name)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(name);

            return builder.AddParameter(name, secret: true)
                .WithDisplayOrder(100)
                .WithTags("secrets")
                .ExcludeFromManifest()
                .ExcludeFromMcp();
        }

        /// <summary>
        /// A parameter the setup tool derived rather than minted, such as a public key. It is not a secret, but it
        /// is left out of the manifest and of MCP for the same reason.
        /// </summary>
        public IResourceBuilder<ParameterResource> AddSetupParameter(string name)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(name);

            return builder.AddParameter(name)
                .WithDisplayOrder(200)
                .WithTags("setup")
                .ExcludeFromManifest()
                .ExcludeFromMcp();
        }
    }

    /// <summary>
    /// Collects nested settings into the flat, double-underscore environment keys, so the app host writes a service's
    /// settings in the shape of its appsettings file rather than as hand-written <c>Section__Sub__Key</c> strings.
    /// </summary>
    public class AppSettingsBuilder(IDictionary<string, object> registry)
    {
        private IDictionary<string, object> Registry { get; } = registry;

        public void Add(string key, string value) => Registry.Add(key, value);

        public void Add(string key, EndpointReference value) => Registry.Add(key, value);

        /// <summary>Adds a value composed from more than one endpoint or parameter.</summary>
        /// <remarks>
        /// The overload that makes a list of endpoints possible. Interpolating endpoints into a plain string calls
        /// <c>ToString()</c> on each reference, so the service receives the type's name instead of an origin, and
        /// nothing fails. <c>ReferenceExpression.Create($"...")</c> captures the same interpolation through Aspire's
        /// own handler, which resolves each reference once the endpoint is allocated.
        /// </remarks>
        public void Add(string key, ReferenceExpression value) => Registry.Add(key, value);

        public void Add(string key, IResourceBuilder<ParameterResource> value) => Registry.Add(key, value);

        /// <summary>
        /// Adds a Data Protection key-protection certificate as the PEM pair every service accepts. In a cluster
        /// the pair is the two halves of a TLS Secret; here it is two parameters.
        /// </summary>
        public void AddKeyPair(IDistributedApplicationBuilder builder, string prefix)
        {
            Add("KeyProtectionCertificatePem", builder.AddSecretParameter(LocalSetupSpec.CertificateParameter(prefix)));
            Add("KeyProtectionPrivateKeyPem", builder.AddSecretParameter(LocalSetupSpec.PrivateKeyParameter(prefix)));
        }

        public void Add(string key, string[] enumerable)
        {
            var i = 0;
            foreach (var item in enumerable)
            {
                Registry.Add($"{key}__{i++}", item);
            }
        }

        public void AddSection(string sectionName, Action<AppSettingsBuilder> sectionBuilder)
        {
            var sectionRegistry = new Dictionary<string, object>();
            sectionBuilder.Invoke(new AppSettingsBuilder(sectionRegistry));

            foreach (var (key, value) in sectionRegistry)
            {
                Registry.Add($"{sectionName}__{key}", value);
            }
        }
    }

    extension(IResourceBuilder<DotnetProjectResource> builder)
    {
        /// <summary>
        /// Takes away a service's own TLS listener and its fixed port, leaving it reachable only through the
        /// gateway and through service discovery.
        /// </summary>
        /// <remarks>
        /// TLS ends once, at the gateway, as it does at an ingress. A certificate on a second port is a second thing
        /// to trust and to name correctly, and it protects only a loopback hop between two processes the same host
        /// started.
        /// <para>
        /// The fixed port goes too. A launch profile names one so the project can run on its own, and it collides
        /// with the gateway or with anything else running. Null means "allocate one", which works because nothing
        /// addresses these services by port.
        /// </para>
        /// </remarks>
        public IResourceBuilder<DotnetProjectResource> WithoutDirectTls()
        {
            ArgumentNullException.ThrowIfNull(builder);

            foreach (var endpoint in builder.Resource.Annotations.OfType<EndpointAnnotation>()
                         .Where(endpoint => endpoint.Name is "https")
                         .ToList())
            {
                builder.Resource.Annotations.Remove(endpoint);
            }

            // By name rather than by scheme, and only the one the launch profile contributed. A service that
            // declares an endpoint of its own — Identity's internal listener — has a reason for the port it
            // asked for, and this is not the place that overrules it.
            foreach (var endpoint in builder.Resource.Annotations.OfType<EndpointAnnotation>()
                         .Where(endpoint => endpoint.Name is "http"))
            {
                endpoint.Port = null;
            }

            return builder;
        }
    }

    extension<T>(IResourceBuilder<T> builder) where T : IResourceWithEnvironment
    {
        /// <summary>Adds environment variables to the resource from a nested settings object.</summary>
        public IResourceBuilder<T> WithAppSettings(Action<AppSettingsBuilder> settingsBuilder)
        {
            var appSettings = new Dictionary<string, object>();
            settingsBuilder.Invoke(new AppSettingsBuilder(appSettings));

            foreach (var (key, value) in appSettings)
            {
                switch (value)
                {
                    case string stringValue:
                        builder.WithEnvironment(key, stringValue);
                        break;
                    case EndpointReference endpointReference:
                        builder.WithEnvironment(key, endpointReference);
                        break;
                    case ReferenceExpression referenceExpression:
                        builder.WithEnvironment(key, referenceExpression);
                        break;
                    case IResourceBuilder<ParameterResource> parameter:
                        builder.WithEnvironment(key, parameter);
                        break;
                }
            }

            return builder;
        }
    }
}
