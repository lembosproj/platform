using System.Security.Claims;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.ServiceDefaults.Api.Auth;

namespace Lembos.Orchestrator.Api;

/// <summary>
/// The platform's own machines on a listener of their own, and nothing else there (ADR006, ADR009).
/// </summary>
/// <remarks>
/// <b>Two guards, and each one works without the other.</b> By listener: the internal schema answers only on the
/// internal port, and the public schema only on other ports. The port is the one the connection arrived on, which the
/// caller cannot set, as with Identity's internal listener. By caller: a token that names one of the platform's own
/// machines is served only on the internal schema, and no other token is served there. So a leaked machine key is
/// useless from where only the published origins can be reached. And a person's token never reaches an operation that
/// only the platform may run, even where the network would carry it.
/// <para>
/// The state endpoint also answers only on the internal port: only a step's tool, on a worker, reaches it (ADR012).
/// </para>
/// </remarks>
internal static class InternalListener
{
    /// <summary>The policy the internal schema is served under: the platform's own machines, and nobody else.</summary>
    public const string InternalCallers = "internal-callers";

    /// <summary>The policy the public schema is served under: anybody but the platform's own machines.</summary>
    public const string PublicCallers = "public-callers";

    extension(IServiceCollection services)
    {
        public IServiceCollection AddInternalListenerPolicies()
        {
            services.AddAuthorizationBuilder()
                .AddPolicy(InternalCallers, policy => policy
                    .RequireAuthenticatedUser()
                    .RequireAssertion(context => IsInternal(context.User)))
                .AddPolicy(PublicCallers, policy => policy
                    .RequireAuthenticatedUser()
                    .RequireAssertion(context => !IsInternal(context.User)));

            return services;
        }
    }

    extension(WebApplication app)
    {
        /// <summary>Each listener answers only for its own schema.</summary>
        /// <remarks>
        /// Runs before authentication, so a request on the wrong listener costs no token introspection.
        /// </remarks>
        public WebApplication UseInternalListener(int? internalPort)
        {
            if (internalPort is not { } port)
            {
                // Said out loud, as Identity says it of its management surface: with no port the internal schema is
                // served on whatever listener user traffic arrives on, and nobody is otherwise told that was decided.
                app.Logger.LogWarning(
                    "No internal listener is configured ({Section}:Port), so the internal schema is served on the public "
                    + "listener. Only the platform's own machines are served it all the same; the network boundary is "
                    + "what is lost.",
                    "Internal");

                return app;
            }

            app.Use((context, next) =>
            {
                var onInternalListener = context.Connection.LocalPort == port;
                var internalOnly = context.Request.Path.StartsWithSegments(PublicSurface.InternalPath)
                                   || context.Request.Path.StartsWithSegments(StateEndpoint.Path);

                if (onInternalListener == internalOnly)
                    return next(context);

                // 404 rather than 403, as Identity's internal listener answers: on the other listener a schema should
                // not appear to exist at all.
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            });

            return app;
        }
    }

    private static bool IsInternal(ClaimsPrincipal user) =>
        user.GetPrincipalId() is { } id && BuiltInServiceAccounts.IsInternal(id);
}
