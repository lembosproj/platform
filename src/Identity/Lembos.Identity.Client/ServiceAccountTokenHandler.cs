using System.Net;
using System.Net.Http.Headers;

namespace Lembos.Identity.Client;

/// <summary>
/// Attaches a service account's token to outbound calls, and renews it once when the server refuses it.
/// </summary>
/// <remarks>
/// The account a call carries is chosen where the client is registered, by <c>WithServiceAccountToken</c>. It is
/// not left to whichever handler the container resolves. If one handler type served every client, adding a second
/// account would silently point the first module's calls at the new account. A client that several accounts
/// share passes a function instead, which picks the account as each call is sent (the Worker's
/// <c>ScopedServiceAccountHandler</c>).
/// </remarks>
public sealed class ServiceAccountTokenHandler(Func<ServiceAccountTokenSource> tokens) : DelegatingHandler
{
    public ServiceAccountTokenHandler(ServiceAccountTokenSource tokens)
        : this(() => tokens)
    {
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var source = tokens();

        // Buffered before the first attempt so the body can be replayed. A request whose content is a one-shot
        // stream cannot be retried at all, and finding that out on the retry path would make the failure appear
        // at token expiry rather than at the call that introduced it.
        if (request.Content is not null)
            await request.Content.LoadIntoBufferAsync(cancellationToken);

        var token = await source.GetTokenAsync(cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await base.SendAsync(request, cancellationToken);

        if (response.StatusCode is not HttpStatusCode.Unauthorized)
            return response;

        // Retried exactly once, on a clone. Re-sending the original instance is not reliably supported and fails
        // in ways that depend on the content type. A second 401 after a fresh token is a configuration or
        // permission problem, and looping on it would turn a misconfiguration into load on the issuer.
        response.Dispose();

        using var retry = await CloneAsync(request, cancellationToken);

        retry.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", await source.RenewAsync(token, cancellationToken));

        return await base.SendAsync(retry, cancellationToken);
    }

    private static async Task<HttpRequestMessage> CloneAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version };

        if (request.Content is not null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            clone.Content = new ByteArrayContent(bytes);

            foreach (var header in request.Content.Headers)
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        foreach (var header in request.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

        foreach (var option in request.Options)
            clone.Options.TryAdd(option.Key, option.Value);

        return clone;
    }
}
