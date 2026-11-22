using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Reads a catalogued specification document, from the server rather than from the reader's browser.
/// </summary>
/// <remarks>
/// <b>Why the server does this.</b> The browser cannot. The Portal's Content-Security-Policy allows
/// <c>connect-src 'self' blob:</c> and names no external host, so the browser refuses a cross-origin fetch before it
/// leaves. That made every catalogued specification report itself as unreachable, in a message that blamed the host.
/// Naming hosts in the policy would fix only half of the problem. A host that serves no
/// <c>Access-Control-Allow-Origin</c> header cannot be read from a browser whatever the policy says, and most internal
/// hosts serve none.
/// <para>
/// Fetching here also means one read per document instead of one per reader, which is what the cache is for. A
/// specification is a published artefact at a versioned address. It does not change once it is published under a tag.
/// </para>
/// <para>
/// <b>What it refuses.</b> The URL is catalogue data, because somebody typed it, and this code runs inside the
/// platform's own network. So by its nature it can be used for server-side request forgery. Scheme, host and size are
/// all checked. Every redirect hop is checked again, not trusted because the first hop was fine.
/// </para>
/// <para>
/// <b>Server-only, and marked so.</b> This library declares <c>browser</c> a supported platform, because most of it is
/// components that could run under WebAssembly. This type could not: it resolves hostnames and opens sockets, and WASM
/// can do neither. The attribute below is a true annotation, not a suppression. The Portal renders interactively on the
/// server, and nothing here was going to run in a browser.
/// </para>
/// </remarks>
[UnsupportedOSPlatform("browser")]
public sealed class SpecDocumentFetcher(
    IHttpClientFactory factory,
    IDistributedCache cache,
    ILogger<SpecDocumentFetcher> logger) : ISpecDocumentFetcher
{
    /// <summary>The registered client's name, so the host can configure it in one place.</summary>
    public const string ClientName = "spec-documents";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a fetched document is held.
    /// </summary>
    /// <remarks>
    /// Short, not unlimited. A version's document is meant to be immutable at its address, but nothing here can
    /// enforce that. A tag can be moved, and a reader who has just corrected a published spec should not be told for an
    /// hour that the fix is not there.
    /// </remarks>
    private static readonly TimeSpan HoldSuccess = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long a failure is held.
    /// </summary>
    /// <remarks>
    /// Much shorter than a success, and the difference is the point. Caching failures at all is deliberate. A spec
    /// host that is down gives every reader on the page the same answer, and retrying on each tab change turns one
    /// outage into a stream of requests. But every replica shares this cache, so a long hold would spread a
    /// thirty-second outage to every replica for five minutes.
    /// </remarks>
    private static readonly TimeSpan HoldFailure = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How many redirects to follow.
    /// </summary>
    /// <remarks>
    /// This code follows redirects by hand, not the handler, because each hop has to be checked against the same rules
    /// as the first. A handler that follows them automatically would take a public URL on to a redirect that points at
    /// the loopback interface. That is the usual way to get around this kind of guard.
    /// </remarks>
    private const int MaxRedirects = 5;

    /// <inheritdoc />
    public async Task<FetchTextResult> FetchAsync(string url, int maxBytes, CancellationToken cancellation)
    {
        if (await ReadCacheAsync(url, cancellation) is { } cached)
            return cached;

        var result = await ReadAsync(url, maxBytes, cancellation);

        await WriteCacheAsync(url, result, cancellation);

        return result;
    }

    /// <summary>
    /// What the shared cache holds for this address, or null for a miss.
    /// </summary>
    /// <remarks>
    /// Redis, not memory, because the Portal runs more than one replica. A per-process cache means one fetch of the
    /// same document per replica, and none of those caches survives a deployment. Redis is also the store that the
    /// Portal already has: the Portal owns no database, and its data protection key ring lives in the same Redis.
    /// <para>
    /// Every cache failure is swallowed. A specification renders well without a cache. An unreachable Redis must only
    /// make this fetch each time, and must not take the page down with it.
    /// </para>
    /// </remarks>
    private async Task<FetchTextResult?> ReadCacheAsync(string url, CancellationToken cancellation)
    {
        try
        {
            var stored = await cache.GetStringAsync(CacheKey(url), cancellation);

            return stored is null ? null : JsonSerializer.Deserialize<FetchTextResult>(stored);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug(exception, "The specification cache could not be read for {Url}.", url);
            return null;
        }
    }

    private async Task WriteCacheAsync(string url, FetchTextResult result, CancellationToken cancellation)
    {
        try
        {
            await cache.SetStringAsync(
                CacheKey(url),
                JsonSerializer.Serialize(result),
                new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = result.Ok ? HoldSuccess : HoldFailure
                },
                cancellation);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug(exception, "The specification cache could not be written for {Url}.", url);
        }
    }

    private static string CacheKey(string url) => $"spec-document::{url}";

    private async Task<FetchTextResult> ReadAsync(string url, int maxBytes, CancellationToken cancellation)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address))
            return new FetchTextResult(false, null, $"'{url}' is not an absolute address.");

        using var client = factory.CreateClient(ClientName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(Timeout);

        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                if (Refuse(address) is { } refusal)
                    return new FetchTextResult(false, null, refusal);

                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                using var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

                if (IsRedirect(response.StatusCode))
                {
                    if (response.Headers.Location is not { } location)
                        return new FetchTextResult(false, null, $"{address} redirected without saying where.");

                    // Relative locations are legal, and resolving against the current hop is what makes the
                    // next iteration's check meaningful.
                    address = new Uri(address, location);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new FetchTextResult(false, null,
                        $"The specification host answered {(int)response.StatusCode} for {address}.");
                }

                return await ReadBodyAsync(response, address, maxBytes, timeout.Token);
            }

            return new FetchTextResult(false, null,
                $"{url} redirected more than {MaxRedirects} times without arriving anywhere.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The reader navigated away. Not a failure to report, and not something to cache.
            throw;
        }
        catch (OperationCanceledException)
        {
            return new FetchTextResult(false, null,
                $"{url} did not respond within {Timeout.TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException exception)
        {
            // Logged with the address because this is the one failure a reader cannot diagnose themselves,
            // and said back to them without the exception's own wording, which names internals.
            logger.LogWarning(exception, "Could not read the specification at {Address}.", address);

            return new FetchTextResult(false, null, $"The specification at {url} could not be read.");
        }
    }

    private static async Task<FetchTextResult> ReadBodyAsync(
        HttpResponseMessage response, Uri address, int maxBytes, CancellationToken cancellation)
    {
        // Checked before reading where the host declares it, so an oversized document costs one header
        // exchange rather than a download that is thrown away.
        if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes)
        {
            return new FetchTextResult(false, null,
                $"The specification at {address} is {declared / 1024} KB, over the {maxBytes / 1024} KB limit.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);

        // Read with a cap rather than to the end: a host that declares no length, or declares a false one,
        // would otherwise decide how much memory this takes.
        var buffer = new byte[maxBytes + 1];
        var total = 0;

        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellation);

            if (read == 0)
                break;

            total += read;
        }

        if (total > maxBytes)
        {
            return new FetchTextResult(false, null,
                $"The specification at {address} is larger than the {maxBytes / 1024} KB limit.");
        }

        return new FetchTextResult(true, System.Text.Encoding.UTF8.GetString(buffer, 0, total), null);
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>
    /// Why this address may not be fetched, or null where it may.
    /// </summary>
    /// <remarks>
    /// The addresses worth refusing are the ones that only this server can reach: its own loopback, the private ranges
    /// that the platform runs in, and the link-local address from which cloud providers serve instance credentials. A
    /// URL is catalogue data, so without this check a person who may add an API could read anything that the Portal can
    /// reach from its place in the network.
    /// <para>
    /// The check resolves a hostname to decide. That leaves a gap between resolving and connecting: a name can answer
    /// with a public address here and with a private one a moment later. Closing that gap needs a callback at connect
    /// time on the socket handler. This check stops the simple attack, not a determined one.
    /// </para>
    /// </remarks>
    private static string? Refuse(Uri address)
    {
        if (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps)
            return $"{address.Scheme} is not a scheme the platform will fetch.";

        IPAddress[] resolved;

        try
        {
            resolved = IPAddress.TryParse(address.Host, out var literal)
                ? [literal]
                : Dns.GetHostAddresses(address.Host);
        }
        catch (SocketException)
        {
            return $"The host {address.Host} could not be resolved.";
        }

        if (resolved.Length == 0)
            return $"The host {address.Host} resolved to nothing.";

        return Array.Exists(resolved, IsPrivate)
            ? $"{address.Host} resolves inside the platform's own network, which specifications are not read from."
            : null;
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
            return true;

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Unique-local and link-local are IPv6's private ranges; a mapped IPv4 address is checked as
            // the IPv4 address it actually is, or the whole check is bypassed by writing ::ffff:127.0.0.1.
            return address.IsIPv6LinkLocal
                   || address.IsIPv6SiteLocal
                   || address.IsIPv6UniqueLocal
                   || (address.IsIPv4MappedToIPv6 && IsPrivate(address.MapToIPv4()));
        }

        var octets = address.GetAddressBytes();

        return octets[0] switch
        {
            10 => true,
            127 => true,
            // 169.254.0.0/16 — link-local, and where a cloud instance's credentials endpoint lives.
            169 when octets[1] == 254 => true,
            172 when octets[1] >= 16 && octets[1] <= 31 => true,
            192 when octets[1] == 168 => true,
            _ => false
        };
    }
}
