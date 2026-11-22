using Lembos.Core.Authorization;
using Lembos.Platform.Worker.Hosting.Authentication;
using Temporalio.Worker.Interceptors;

namespace Lembos.Platform.Worker.Hosting;

/// <summary>
/// Runs every activity on one worker as that worker's service account.
/// </summary>
/// <remarks>
/// The queue a worker polls belongs to exactly one worker, so this is the one place that can tie the identity to the
/// fleet that ran the work, rather than to a line each activity author has to remember.
/// </remarks>
internal sealed class ServiceAccountInterceptor(BuiltInServiceAccount account) : IWorkerInterceptor
{
    public ActivityInboundInterceptor InterceptActivity(ActivityInboundInterceptor next) =>
        new Inbound(next, account);

    private sealed class Inbound(ActivityInboundInterceptor next, BuiltInServiceAccount account)
        : ActivityInboundInterceptor(next)
    {
        public override async Task<object?> ExecuteActivityAsync(ExecuteActivityInput input)
        {
            using var _ = ServiceAccountScope.Enter(account);

            return await base.ExecuteActivityAsync(input);
        }
    }
}
