using Lembos.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Lembos.ServiceDefaults;

/// <summary>
/// Binds a service's configuration section by section, collecting what is wrong instead of throwing at the
/// first problem.
/// </summary>
/// <remarks>
/// Used through <c>LoadConfiguration</c>, which throws once at the end if anything was collected. Throwing
/// <em>once</em> is the point. A service reads several sections, and they are usually wrong together: a deployment
/// that forgot to supply one block usually forgot the next one too. Reporting them one restart at a time turns a
/// minute of fixing into a morning.
/// <para>
/// A section that fails to bind still yields an instance carrying its defaults, so composition can continue
/// far enough to check the rest. Nothing runs on those values: the throw happens before the host is built.
/// </para>
/// </remarks>
public sealed class ConfigurationLoader(IServiceCollection services, IConfiguration configuration)
{
    private readonly List<string> _failures = [];

    /// <summary>
    /// Binds one section, registers it, and records anything wrong with it.
    /// </summary>
    /// <param name="sectionName">
    /// Taken from the configuration type's own <c>SectionName</c> constant, so the binding and the type
    /// cannot drift apart.
    /// </param>
    /// <param name="required">
    /// Whether the section must be present. False where the type's defaults are a documented, working
    /// configuration — a developer running one service alone should not have to supply settings the app host
    /// would otherwise send.
    /// </param>
    /// <param name="strict">
    /// Whether a key matching no property is an error. On by default, and the reason this method exists at
    /// all. The binder converts what it recognises and <b>silently ignores what it does not</b>. So a misspelled
    /// key, in a service's own settings or in what the app host distributes, leaves the property at its default
    /// with nothing logged. That looks the same as nobody having configured it, and it is how a platform contract
    /// comes to advertise a setting that is not in force.
    /// </param>
    public T Add<T>(string sectionName, bool required = true, bool strict = true) where T : class, new()
    {
        var section = configuration.GetSection(sectionName);

        if (required && !section.Exists())
        {
            _failures.Add(
                $"Section '{sectionName}' is required and was not supplied. It is bound to {typeof(T).Name}, "
                + "which this service cannot run without.");

            return Register(new T());
        }

        T value;

        try
        {
            value = section.Get<T>(binder => binder.ErrorOnUnknownConfiguration = strict) ?? new T();
        }
        catch (InvalidOperationException exception)
        {
            // The binder's own message names the offending key and the target type, which is more than this
            // could reconstruct — an unconvertible value and an unknown key read very differently.
            _failures.Add($"Section '{sectionName}' could not be bound to {typeof(T).Name}: {exception.Message}");

            return Register(new T());
        }

        if (value is IValidatableConfig validatable)
            _failures.AddRange(validatable.Validate());

        return Register(value);
    }

    /// <summary>
    /// Records a failure that belongs to no single section.
    /// </summary>
    /// <remarks>
    /// For a rule that a section cannot check by itself, because it depends on something outside the section.
    /// That is almost always the host environment, which a configuration object should not hold. Identity keeps
    /// such rules in an <c>IValidateOptions</c>, because its settings are one bound root. A service that composes
    /// several sections has no other place for them, and throwing at once would lose the one-pass reporting this
    /// class exists for.
    /// </remarks>
    public void Fail(string message) => _failures.Add(message);

    /// <summary>Reports everything collected, or nothing at all.</summary>
    internal void ThrowIfInvalid()
    {
        if (_failures.Count is 0)
            return;

        throw new InvalidOperationException(
            $"This service's configuration is not valid:{Environment.NewLine}"
            + string.Join(Environment.NewLine, _failures.Select(failure => $"  - {failure}")));
    }

    /// <summary>
    /// Registers the bound instance in both shapes.
    /// </summary>
    /// <remarks>
    /// This codebase injects the bare type in most places and <c>IOptions&lt;T&gt;</c> where a framework
    /// integration expects it. Registering one and not the other would make the choice of injection style
    /// something every consumer has to know about the registration.
    /// </remarks>
    private T Register<T>(T value) where T : class
    {
        services.AddSingleton(value);
        services.AddSingleton(Options.Create(value));

        return value;
    }
}
