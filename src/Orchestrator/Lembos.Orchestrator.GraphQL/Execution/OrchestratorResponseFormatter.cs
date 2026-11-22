using System.Net;
using HotChocolate.AspNetCore;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.Execution;
using Microsoft.AspNetCore.Http;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>
/// Answers a spent window with <c>429</c> and <c>Retry-After</c>, around the error a caller reads.
/// </summary>
/// <remarks>
/// A refused subscription answered <c>200</c> reads to a client as the stream opening. A client that asks for
/// <c>application/json</c> still gets <c>200</c> and the header, because it stops at any other status before it reads
/// the body (ADR009).
/// </remarks>
internal sealed class OrchestratorResponseFormatter(
    HttpResponseFormatterOptions options,
    ITimeProvider timeProvider) : DefaultHttpResponseFormatter(options, timeProvider)
{
    protected override HttpStatusCode OnDetermineStatusCode(
        OperationResult result,
        FormatInfo format,
        HttpStatusCode? proposedStatusCode) =>
        format.Kind is not ResponseContentType.Json && RefusalIn(result) is not null
            ? HttpStatusCode.TooManyRequests
            : base.OnDetermineStatusCode(result, format, proposedStatusCode);

    protected override void OnWriteResponseHeaders(
        OperationResult result,
        FormatInfo format,
        IHeaderDictionary headers)
    {
        if (RefusalIn(result)?.Extensions is { } extensions
            && extensions.TryGetValue(OrchestratorErrorFilter.RetryAfterExtension, out var seconds)
            && seconds is not null)
        {
            headers.RetryAfter = seconds.ToString();
        }

        base.OnWriteResponseHeaders(result, format, headers);
    }

    private static IError? RefusalIn(OperationResult result) =>
        result.Errors?.FirstOrDefault(error => error.Code == OrchestratorErrorFilter.RateLimited);
}
