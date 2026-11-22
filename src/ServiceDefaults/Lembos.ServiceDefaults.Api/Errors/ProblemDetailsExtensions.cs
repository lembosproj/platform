using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lembos.ServiceDefaults.Api.Errors;

/// <summary>
/// Maps an exception to a status code and a <c>ProblemDetails</c> body.
/// </summary>
/// <remarks>
/// The service supplies the mapping, and this package does not build it in, because the exception types belong
/// to the service's own layers. This package must not reference the Orchestrator's domain to know that a domain
/// exception is a 409.
/// </remarks>
/// <param name="Status">The HTTP status code.</param>
/// <param name="Title">
/// A stable, human-readable summary. Deliberately not the exception message: a caller keys off the status and
/// the type, and a message that changes with a value is a message that cannot be matched on.
/// </param>
/// <param name="Extensions">
/// Additional members for the problem document. Validation errors are the case that matters: a caller needs to
/// know which field was wrong, and a single sentence cannot say it.
/// </param>
public sealed record ProblemMapping(
    int Status,
    string Title,
    IReadOnlyDictionary<string, object?>? Extensions = null);

public static class ProblemDetailsExtensions
{
    extension(IServiceCollection services)
    {
        /// <param name="map">
        /// Returns a mapping for an exception, or null to let it fall through as an unhandled fault. Falling
        /// through is the right default for anything unrecognised: reporting an unknown exception as a 400
        /// would blame the caller for a bug in the service.
        /// </param>
        public IServiceCollection AddLembosProblemDetails(Func<Exception, ProblemMapping?> map)
        {
            services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            {
                // The trace id ties a response to the span the telemetry behavior recorded, so a caller
                // reporting a failure hands over something that can actually be looked up.
                context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
            });

            services.AddSingleton(new ExceptionMap(map));
            services.AddExceptionHandler<MappedExceptionHandler>();

            return services;
        }
    }

    extension(WebApplication app)
    {
        public WebApplication UseLembosExceptionHandling()
        {
            app.UseExceptionHandler();
            // Turns a bare status code with no body — a 404 from an unmatched route, a 405 — into the same
            // problem shape as everything else, so a client has one response format to parse.
            app.UseStatusCodePages();

            return app;
        }
    }
}

internal sealed record ExceptionMap(Func<Exception, ProblemMapping?> Map);

internal sealed class MappedExceptionHandler(
    ExceptionMap map,
    IProblemDetailsService problemDetails,
    IHostEnvironment environment,
    ILogger<MappedExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var mapping = map.Map(exception);

        if (mapping is null)
        {
            // Unrecognised: logged with the exception, and left to the default handler so it becomes a 500.
            // The message is deliberately not written into the response — an unexpected exception's message
            // can carry anything, including connection strings.
            logger.LogError(exception, "Unhandled exception processing {Path}.", httpContext.Request.Path);
            return false;
        }

        httpContext.Response.StatusCode = mapping.Status;

        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = mapping.Status,
            Title = mapping.Title,
            // The message is included only where the service classified the exception, because those messages
            // are written for a caller — a policy's authored refusal, or which field failed validation.
            Detail = exception.Message
        };

        if (mapping.Extensions is not null)
            foreach (var (key, value) in mapping.Extensions)
                problem.Extensions[key] = value;

        if (environment.IsDevelopment())
            problem.Extensions["exception"] = exception.GetType().Name;

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception
        });
    }
}
