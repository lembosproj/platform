using System.Net;
using System.Net.Sockets;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;

/// <summary>
/// Connects a webhook only to the public internet. Whoever may change a group chooses where its webhook points, and the
/// Worker sends from inside the installation's network, beside the Orchestrator, Identity's internal listener, Temporal
/// and the cloud's metadata endpoint (ADR020).
/// </summary>
internal sealed class AddressGuard(bool allowPrivate)
{
    public SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectCallback = ConnectAsync
    };

    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = Allow(endpoint.Host, await Dns.GetHostAddressesAsync(endpoint.Host, ct));

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>The addresses a host resolved to, when every one of them may be connected to.</summary>
    /// <exception cref="ApplicationFailureException">
    /// When any one may not. A name with one refused address is refused for all of them.
    /// </exception>
    internal IPAddress[] Allow(string host, IPAddress[] addresses)
    {
        if (allowPrivate)
            return addresses;

        foreach (var address in addresses)
        {
            if (Refusal(address) is not { } why)
                continue;

            var which = host == address.ToString() ? $"{address} is {why}" : $"{host} resolves to {address}, {why}";
            throw new ApplicationFailureException(
                $"{which}: a webhook is only sent to an endpoint on the public internet.",
                errorType: WebhookSender.Refused,
                nonRetryable: true);
        }

        return addresses;
    }

    /// <summary>Why a webhook is not sent to the address, or null for an address on the public internet.</summary>
    internal static string? Refusal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            return Refusal(address.MapToIPv4());

        if (IPAddress.IsLoopback(address))
            return "a loopback address";

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.Equals(IPAddress.IPv6Any) ? "the unspecified address"
                : address.IsIPv6LinkLocal ? "a link-local address"
                : address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal ? "a private address"
                : address.IsIPv6Multicast ? "a multicast address"
                : null;
        }

        var bytes = address.GetAddressBytes();
        return bytes switch
        {
            [0, ..] => "the unspecified address",
            [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] => "a private address",
            [100, >= 64 and <= 127, ..] => "a shared address, inside a carrier's network",
            [169, 254, ..] => "a link-local address",
            [>= 224 and <= 239, ..] => "a multicast address",
            [>= 240, ..] => "a reserved address",
            _ => null
        };
    }
}
