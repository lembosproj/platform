using Lembos.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Lembos.ServiceDefaults;

public static class ConfigurationExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        /// <summary>
        /// Binds and checks a service's whole configuration in one pass, reporting every problem together.
        /// </summary>
        /// <remarks>
        /// The alternative is a validated bind per section, each throwing on the first problem it finds. That
        /// makes a misconfigured deployment a sequence of restarts, and each restart here brings a database up
        /// before it reports the next thing to fix. Collecting first turns that into one message.
        /// <para>
        /// It also gives each service one place that answers "what does this service read". A scattered set of
        /// calls cannot answer that. Each call says what its caller needed, never what the service as a whole
        /// expects to be given.
        /// </para>
        /// </remarks>
        public T LoadConfiguration<T>(Func<ConfigurationLoader, T> load)
        {
            var loader = new ConfigurationLoader(builder.Services, builder.Configuration);
            var configuration = load(loader);

            loader.ThrowIfInvalid();

            return configuration;
        }

        /// <summary>
        /// Binds a configuration section, checks it, and refuses to start on anything wrong with it.
        /// </summary>
        /// <param name="sectionName">
        /// The section path, taken from the configuration type's own <c>SectionName</c> constant so the
        /// binding and the type cannot drift apart.
        /// </param>
        /// <param name="required">
        /// Whether the section must be present. False where the type's defaults are a documented, working
        /// configuration — a developer running one service alone should not have to supply settings the app
        /// host would have sent.
        /// </param>
        /// <param name="strict">
        /// Whether a key in the section that matches no property is an error. On by default, and it is the
        /// point of this method.
        /// <para>
        /// The binder converts what it recognises and <b>silently ignores what it does not</b>. A misspelled
        /// key — in a service's own settings, or in what the app host distributes — therefore leaves the
        /// property at its default with nothing logged, which is indistinguishable from nobody having
        /// configured it. That is how a platform contract comes to advertise thresholds that are not in
        /// force. Turn it off only for a section a service shares with settings it does not model.
        /// </para>
        /// </param>
        /// <returns>
        /// The bound instance, which is also registered as a singleton and as <c>IOptions&lt;T&gt;</c> —
        /// returned because composition frequently has to branch on it before the container exists.
        /// </returns>
        public T AddValidatedConfig<T>(string sectionName, bool required = true, bool strict = true)
            where T : class, new() =>
            builder.Services.AddValidatedConfig<T>(builder.Configuration, sectionName, required, strict);
    }

    extension(IServiceCollection services)
    {
        /// <summary>
        /// The same binding and checking, for the shared <c>Add*</c> extensions.
        /// </summary>
        /// <remarks>
        /// Those take a service collection and a configuration rather than the host builder, because they are
        /// called from a service's composition root and have no reason to hold the builder. This overload
        /// exists so the rule they apply is the same one, rather than a second implementation that drifts.
        /// </remarks>
        public T AddValidatedConfig<T>(
            IConfiguration configuration,
            string sectionName,
            bool required = true,
            bool strict = true) where T : class, new()
        {
            var section = configuration.GetSection(sectionName);

            if (required && !section.Exists())
            {
                throw new InvalidOperationException(
                    $"Configuration section '{sectionName}' is required and was not supplied. It is bound to "
                    + $"{typeof(T).Name}, which this service cannot run without.");
            }

            T value;

            try
            {
                value = section.Get<T>(binder => binder.ErrorOnUnknownConfiguration = strict) ?? new T();
            }
            catch (InvalidOperationException exception)
            {
                // The binder's own message names the key and the target type, which is more than this could
                // reconstruct. Wrapped only to say which section was being read and that startup stops here.
                throw new InvalidOperationException(
                    $"Configuration section '{sectionName}' could not be bound to {typeof(T).Name}: "
                    + exception.Message, exception);
            }

            if (value is IValidatableConfig validatable)
            {
                var failures = validatable.Validate().ToList();

                if (failures.Count > 0)
                {
                    throw new InvalidOperationException(
                        $"Configuration section '{sectionName}' is not valid:{Environment.NewLine}"
                        + string.Join(Environment.NewLine, failures.Select(failure => $"  - {failure}")));
                }
            }

            // Both shapes. This codebase injects the bare type in most places and IOptions<T> where a
            // framework integration expects it; registering one and not the other makes the choice of
            // injection style a thing callers have to know about the registration.
            services.AddSingleton(value);
            services.AddSingleton(Options.Create(value));

            return value;
        }
    }

    extension(IConfiguration configuration)
    {
        /// <summary>
        /// Reads a setting that the service cannot run without, failing at startup rather than at first use.
        /// </summary>
        /// <remarks>
        /// Otherwise a missing issuer URL or client secret appears as an authentication failure on the first
        /// request, which looks like a caller problem rather than a deployment one.
        /// </remarks>
        public string GetRequiredValue(string key)
        {
            if (configuration[key] is { } value)
                return value;

            // Reported with the section path, so a missing "Identity:ClientSecret" is findable in the file
            // rather than being reported as a bare "ClientSecret" that appears in several sections.
            var path = (configuration as IConfigurationSection)?.Path;
            var fullKey = string.IsNullOrEmpty(path) ? key : $"{path}:{key}";

            throw new InvalidOperationException($"Configuration '{fullKey}' is required and was not supplied.");
        }

        /// <summary>
        /// Resolves a value that may be a service-discovery name (<c>https+http://identity</c>) into the
        /// concrete origin that service is listening on, leaving an ordinary absolute URL untouched.
        /// </summary>
        /// <remarks>
        /// Some consumers need the address at registration time, synchronously, where the async
        /// <c>ServiceEndpointResolver</c> cannot be awaited. A token issuer is one: it is compared against the
        /// <c>iss</c> claim, so the scheme-prefixed name cannot be handed over as it is. The host publishes the
        /// resolved endpoints as configuration (<c>services:{name}:{scheme}:{index}</c>), which is the same source
        /// that discovery itself reads.
        /// </remarks>
        /// <returns>The resolved origin, or the original value when it is not a discovery name.</returns>
        public string? ResolveServiceUrl(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
                return value;

            // "https+http" means https preferred, http acceptable. A single-scheme name has no '+' and is
            // tried on its own.
            var schemes = uri.Scheme.Split('+', StringSplitOptions.RemoveEmptyEntries);
            if (schemes is not { Length: > 0 } || schemes.Any(scheme => scheme is not ("http" or "https")))
                return value;

            var serviceName = uri.Host;

            foreach (var scheme in schemes)
            {
                if (configuration[$"services:{serviceName}:{scheme}:0"] is { Length: > 0 } resolved)
                    return resolved.TrimEnd('/');
            }

            // Not launched by a host that publishes endpoints. Returning the original keeps the failure at the
            // point of use, where the value is visible, rather than turning it into a null here.
            return value;
        }
    }
}
