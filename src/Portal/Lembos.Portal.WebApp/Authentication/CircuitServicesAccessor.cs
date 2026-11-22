using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>
/// Makes the current circuit's service scope reachable from code that runs outside it.
/// </summary>
/// <remarks>
/// <c>HttpClient</c> message handlers need it. <c>IHttpClientFactory</c> builds a handler chain in its own scope and
/// caches it for minutes across many users. So a handler cannot take a scoped dependency: it would attach one person's
/// bearer token to another person's request. <c>IHttpContextAccessor</c> does not help, because a Blazor circuit has no
/// <c>HttpContext</c>. This uses the same shape as <c>IHttpContextAccessor</c>: a singleton over an <c>AsyncLocal</c>,
/// set around each inbound circuit activity and cleared afterwards.
/// </remarks>
public sealed class CircuitServicesAccessor
{
    private static readonly AsyncLocal<IServiceProvider?> Current = new();

    /// <summary>The circuit's scope, or null when not running inside one.</summary>
    public IServiceProvider? Services
    {
        get => Current.Value;
        set => Current.Value = value;
    }
}

/// <summary>
/// Publishes the circuit's scope for the duration of each inbound activity.
/// </summary>
internal sealed class CircuitServicesAccessorHandler(
    IServiceProvider services,
    CircuitServicesAccessor accessor) : CircuitHandler
{
    // Ordered after the framework's own handlers; the value only has to be in place while user code runs.
    public override int Order => int.MaxValue;

    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
        Func<CircuitInboundActivityContext, Task> next) =>
        async context =>
        {
            accessor.Services = services;

            try
            {
                await next(context);
            }
            finally
            {
                // Cleared even on failure. A leaked value outlives the activity and would hand the next
                // caller on this thread a scope belonging to somebody else.
                accessor.Services = null;
            }
        };
}
