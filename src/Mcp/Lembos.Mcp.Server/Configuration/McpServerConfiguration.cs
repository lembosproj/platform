using Lembos.ServiceDefaults;

namespace Lembos.Mcp.Server.Configuration;

internal sealed record McpServerConfiguration(McpConfig Mcp, IdentityConfig Identity, PlatformServicesConfig Services);

internal static class McpServerConfigurationExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        /// <summary>Binds and checks everything this server reads, once.</summary>
        public McpServerConfiguration AddMcpServerConfiguration() =>
            builder.LoadConfiguration(load => new McpServerConfiguration(
                load.Add<McpConfig>(McpConfig.SectionName),
                load.Add<IdentityConfig>(IdentityConfig.SectionName).Resolved(builder.Configuration.ResolveServiceUrl),
                load.Add<PlatformServicesConfig>(PlatformServicesConfig.SectionName)));
    }
}
