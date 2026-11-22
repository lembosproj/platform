using Lembos.Core.Authorization;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Hosting.Authentication;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Hosting;

/// <summary>
/// What one worker's registrations compose against: its Temporal worker, its host, and <b>its own</b> identity.
/// </summary>
internal sealed class QueueWorkerContext(
    IHostApplicationBuilder builder,
    ITemporalWorkerServiceOptionsBuilder worker,
    BuiltInServiceAccount serviceAccount,
    PlatformServicesConfig services)
{
    public IHostApplicationBuilder Builder { get; } = builder;

    /// <summary>The Temporal worker already bound to this worker's queue.</summary>
    public ITemporalWorkerServiceOptionsBuilder Worker { get; } = worker;

    public PlatformServicesConfig Services { get; } = services;

    public IServiceCollection ServiceCollection => Builder.Services;

    /// <summary>
    /// Makes a client authenticate as <em>this</em> worker's service account.
    /// </summary>
    /// <remarks>
    /// The account is closed over rather than taken as an argument, so a registration cannot give a client an authority
    /// its worker was not granted.
    /// </remarks>
    public IHttpClientBuilder Authenticate(IHttpClientBuilder client) =>
        client.WithServiceAccount(serviceAccount);
}
