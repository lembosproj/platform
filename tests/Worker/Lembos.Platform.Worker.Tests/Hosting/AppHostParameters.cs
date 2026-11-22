extern alias apphost;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.Configuration;

namespace Lembos.Platform.Worker.Tests.Hosting;

/// <summary>
/// The app host's parameters, without starting the app host.
/// </summary>
/// <remarks>
/// Credentials for external services are set with <c>aspire secret set</c>, which stores them in the app
/// host's user secrets rather than in the repository. Reading them therefore means building the app host's
/// configuration — but only its configuration: <c>CreateAsync</c> composes the builder and nothing is ever
/// built or started, so no container, database or service is involved and these tests stay fast.
/// </remarks>
[TestClass]
public static class AppHostParameters
{
    private static IConfiguration? _configuration;

    [AssemblyInitialize]
    public static async Task LoadAsync(TestContext context)
    {
        var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<apphost::Projects.Lembos_AppHost>(context.CancellationToken);

        _configuration = builder.Configuration;
    }

    /// <summary>A parameter's value, or null when it is not configured.</summary>
    public static string? Get(string name) => _configuration?[$"Parameters:{name}"];
}
