using Lembos.Identity.Server.Endpoints;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// What the management surface answers its one caller, the Worker, whatever happened: JSON, never a page.
/// </summary>
[TestClass]
public class AdminSurfaceAnswerTests
{
    private static (DefaultHttpContext Http, EndpointFilterInvocationContext Context) Request(
        CancellationToken aborted = default)
    {
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
            RequestAborted = aborted
        };

        http.Request.Method = HttpMethods.Put;
        http.Request.Path = "/admin/accounts/01a19753-e731-7540-82bf-f182f0c46449/roles";
        http.Features.Set<IStatusCodePagesFeature>(new StatusCodePagesFeature());

        return (http, new DefaultEndpointFilterInvocationContext(http));
    }

    // Why: the exception handler re-executed its page with the request's method, and a PUT was answered 405. The
    // Identity sync raises a 4xx non-retryable, so a failure the next attempt would have cleared ended the workflow.
    [TestMethod]
    public async Task AnUnhandledError_IsAnsweredAsAProblem_ThatTheSyncRetries()
    {
        // Given
        var (http, context) = Request();
        EndpointFilterDelegate failing = _ => throw new InvalidOperationException("The store refused the write.");

        // When
        var answer = await AdminEndpoints.AnswerAsJsonAsync(context, failing);

        // Then
        var problem = Assert.IsInstanceOfType<ProblemHttpResult>(answer);
        Assert.AreEqual(StatusCodes.Status500InternalServerError, problem.StatusCode);
        Assert.IsFalse(http.Features.Get<IStatusCodePagesFeature>()!.Enabled);
    }

    // Why: a request its caller has gone from is not Identity failing, and logging one as an error would be noise in
    // the log a person reads for the real ones.
    [TestMethod]
    public async Task ARequestItsCallerLeft_IsNotAnsweredAsAFailure()
    {
        // Given
        using var left = new CancellationTokenSource();
        await left.CancelAsync();
        var (_, context) = Request(left.Token);
        EndpointFilterDelegate cancelled = _ => throw new OperationCanceledException(left.Token);

        // When
        var answer = () => AdminEndpoints.AnswerAsJsonAsync(context, cancelled).AsTask();

        // Then
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(answer);
    }
}
