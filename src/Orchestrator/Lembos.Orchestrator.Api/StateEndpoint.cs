using System.Net.Http.Headers;
using System.Text;
using DispatchR;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Exceptions;

namespace Lembos.Orchestrator.Api;

/// <summary>
/// Terraform's <c>http</c> backend, for the state the platform keeps: read, write, lock and unlock at an
/// instance's state address (ADR012).
/// </summary>
/// <remarks>
/// <b>Not GraphQL, because this is the protocol Terraform uses.</b> Its backend sends GET, POST, LOCK and UNLOCK to
/// one address with a username and password. It reads the status codes it was written against, such as 423 with the
/// holder's lock info for a lock it may not take. Each thing it asks for still goes through the pipeline as a request
/// of its own.
/// <para>
/// <b>The access token is the authority.</b> A group's tool presents what <c>issueStateAccess</c> gave it. The token
/// says which group execution and address it is for, and whether it may write. The requests are sent as the platform,
/// whose only permission for them is the one these requests need, and each request checks the token. The endpoint is
/// served on the internal listener only (ADR006).
/// </para>
/// <para>
/// DELETE is refused: state is removed when its subject is taken down, never because a tool asked.
/// </para>
/// </remarks>
internal static class StateEndpoint
{
    public const string Path = "/state";

    /// <summary>
    /// What the endpoint dispatches: the requests that no GraphQL field serves, because Terraform sends them here.
    /// </summary>
    internal static readonly IReadOnlyList<Type> Requests =
        [typeof(ReadStateQuery), typeof(WriteStateCommand), typeof(LockStateCommand), typeof(UnlockStateCommand)];

    extension(WebApplication app)
    {
        public WebApplication MapStateEndpoint()
        {
            app.MapMethods($"{Path}/{{**address}}", ["GET", "POST", "DELETE", "LOCK", "UNLOCK"], AnswerAsync)
                .AllowAnonymous()
                .ExcludeFromDescription();

            return app;
        }
    }

    private static async Task<IResult> AnswerAsync(HttpContext context, string address, CancellationToken ct)
    {
        if (Password(context.Request) is not { } token)
            return Unauthenticated();

        // Before anything resolves the caller: the pipeline asks the principal of this scope, and here it is the
        // platform, answering for the group execution whose token is checked by each request.
        context.RequestServices.GetRequiredService<ActingAsPlatform>().TurnOn();
        var mediator = context.RequestServices.GetRequiredService<IMediator>();

        try
        {
            switch (context.Request.Method)
            {
                case "GET":
                    return await mediator.Send(new ReadStateQuery(address, token), ct) is { } content
                        ? Results.Bytes(content, "application/json")
                        : Results.NoContent();

                case "POST":
                    await mediator.Send(
                        new WriteStateCommand(address, token, context.Request.Query["ID"].FirstOrDefault(), await BodyAsync(context.Request, ct)),
                        ct);
                    return Results.Ok();

                case "LOCK":
                    var outcome = await mediator.Send(new LockStateCommand(address, token, await TextAsync(context.Request, ct)), ct);

                    // Terraform reads the holder's lock info from the body of a refusal, and prints it.
                    return outcome.Acquired
                        ? Results.Ok()
                        : Results.Text(outcome.HolderInfo, "application/json", Encoding.UTF8, StatusCodes.Status423Locked);

                case "UNLOCK":
                    await mediator.Send(new UnlockStateCommand(address, token, await TextAsync(context.Request, ct)), ct);
                    return Results.Ok();

                default:
                    return Results.Text(
                        "State is taken away with what it describes, never by a tool asking.",
                        statusCode: StatusCodes.Status405MethodNotAllowed);
            }
        }
        catch (StateAccessRefusedException refused)
        {
            return refused.Unrecognised
                ? Unauthenticated()
                : Results.Text(refused.Message, statusCode: StatusCodes.Status403Forbidden);
        }
        catch (NotFoundException missing)
        {
            return Results.Text(missing.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (RuleViolationException refused)
        {
            // A write without the lock, of another lineage or an older serial: what Terraform reports as a conflict.
            return Results.Text(refused.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    /// <summary>The password of a Basic sign-in, which is the whole access; null when none was sent.</summary>
    private static string? Password(HttpRequest request)
    {
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header)
            || !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase)
            || header.Parameter is null)
        {
            return null;
        }

        try
        {
            var pair = Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter));
            var colon = pair.IndexOf(':');

            return colon < 0 || colon == pair.Length - 1 ? null : pair[(colon + 1)..];
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static IResult Unauthenticated() =>
        Results.Text(
            "State is reached with the access issued to the group execution.",
            statusCode: StatusCodes.Status401Unauthorized);

    private static async Task<byte[]> BodyAsync(HttpRequest request, CancellationToken ct)
    {
        using var content = new MemoryStream();
        await request.Body.CopyToAsync(content, ct);
        return content.ToArray();
    }

    private static async Task<string> TextAsync(HttpRequest request, CancellationToken ct) =>
        Encoding.UTF8.GetString(await BodyAsync(request, ct));
}
