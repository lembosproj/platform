using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tools.Execution.Capacity;

/// <summary>
/// Evicts what no step has used for <see cref="WorkspaceConfig.CacheRetention"/> from the two shared
/// caches (ADR012).
/// </summary>
/// <remarks>
/// The caches are the only thing on a worker's volume that keeps growing. Every provider version and every pinned
/// tool that a blueprint ever named stays until something removes it. Use is recorded by touching an entry: a tool
/// when a step takes it, a provider when <c>init</c> links it. So the janitor removes only what nothing has asked for
/// in a month. The next step that wants a removed entry fetches it again.
/// <para>
/// The first sweep runs a minute after start, and then every six hours. That is often enough that a volume does not
/// fill between sweeps. It is rarely enough that steps do not queue behind the exclusive gate that a sweep takes.
/// </para>
/// </remarks>
internal sealed class WorkspaceJanitor(
    WorkspaceConfig workspace,
    ToolchainProvisioner toolchain,
    TimeProvider clock,
    ILogger<WorkspaceJanitor> logger) : BackgroundService
{
    private static readonly TimeSpan FirstSweep = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var next = FirstSweep;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(next, clock, stoppingToken);
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure)
            {
                // A sweep that failed is a sweep that runs again in six hours; it is never a reason to stop.
                logger.LogWarning(failure, "Sweeping the tool caches failed; trying again at the next interval.");
            }

            next = Interval;
        }
    }

    internal async Task SweepAsync(CancellationToken ct)
    {
        var providers = await PluginCacheLock.EvictUnusedAsync(
            workspace.PluginCacheDirectory, workspace.CacheRetention, logger, ct, clock.GetUtcNow().UtcDateTime);

        var tools = await toolchain.EvictUnusedAsync(workspace.CacheRetention, ct, clock.GetUtcNow().UtcDateTime);

        if (providers + tools > 0)
        {
            logger.LogInformation(
                "Evicted {Providers} provider version(s) and {Tools} tool version(s) unused for {Retention}.",
                providers, tools, workspace.CacheRetention);
        }
    }
}
