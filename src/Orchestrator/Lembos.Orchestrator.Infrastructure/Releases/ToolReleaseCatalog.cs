using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Microsoft.Extensions.Caching.Memory;

namespace Lembos.Orchestrator.Infrastructure.Releases;

/// <summary>The releases a standard tool's publisher lists, read from the publisher's own index.</summary>
/// <remarks>
/// Each index is read whole and kept for an hour. A failed read is not kept, so the next call tries again instead of
/// answering "nothing" for an hour. Pre-releases are left out, because an alpha beside the stable versions reads as
/// the newest and would get picked as a pin.
/// <para>
/// None of them is GitHub's REST API. Without a token it answers 60 requests an hour for each address, and the
/// address of a cloud runner or a NAT gateway is shared: once others have spent them, the picker offers no versions.
/// </para>
/// </remarks>
internal sealed class ToolReleaseCatalog(IHttpClientFactory clients, IMemoryCache cache) : IToolReleaseCatalog
{
    public const string HttpClientName = "tool-releases";

    /// <summary>Every Terraform version HashiCorp shipped, with its builds; only the version names are read.</summary>
    internal static readonly Uri TerraformIndex = new("https://releases.hashicorp.com/terraform/index.json");

    /// <summary>Every OpenTofu version, with its files, as OpenTofu's installer reads them; only the ids are read.</summary>
    internal static readonly Uri OpenTofuIndex = new("https://get.opentofu.org/tofu/api.json");

    /// <summary>
    /// Helm's repository, asked for its tags the way <c>git ls-remote --tags</c> asks: git's protocol v2, which sends
    /// only the refs asked for. The plain ref listing also sends every pull request's, many times the size.
    /// </summary>
    internal static readonly Uri HelmRepository = new("https://github.com/helm/helm.git/git-upload-pack");

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    public async Task<IReadOnlyList<ToolReleaseModel>> ListAsync(
        BlueprintToolType tool,
        CancellationToken ct = default)
    {
        var key = $"tool-releases:{tool}";

        if (cache.TryGetValue(key, out IReadOnlyList<ToolReleaseModel>? kept) && kept is not null)
            return kept;

        var releases = tool switch
        {
            BlueprintToolType.Terraform => await ReadAsync(tool, () => new HttpRequestMessage(HttpMethod.Get, TerraformIndex),
                Json(ParseHashiCorpIndex), ct),
            BlueprintToolType.OpenTofu => await ReadAsync(tool, () => new HttpRequestMessage(HttpMethod.Get, OpenTofuIndex),
                Json(ParseOpenTofuIndex), ct),
            BlueprintToolType.Helm => await ReadAsync(tool, HelmTagsRequest, ParseHelmTagsAsync, ct),
            _ => []
        };

        cache.Set(key, releases, Lifetime);
        return releases;
    }

    private async Task<IReadOnlyList<ToolReleaseModel>> ReadAsync(
        BlueprintToolType tool,
        Func<HttpRequestMessage> request,
        Func<Stream, CancellationToken, Task<IEnumerable<string>>> versions,
        CancellationToken ct)
    {
        using var client = clients.CreateClient(HttpClientName);
        using var message = request();
        var host = message.RequestUri!.Host;

        try
        {
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!response.IsSuccessStatusCode)
            {
                throw new ToolReleaseIndexUnavailableException(
                    $"{host} answered {(int)response.StatusCode} {response.ReasonPhrase} for {tool}'s releases.");
            }

            await using var content = await response.Content.ReadAsStreamAsync(ct);
            return Stable(await versions(content, ct));
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
        {
            // Including a timeout, which HttpClient reports as a cancellation; the caller's own cancellation
            // is not one of these, because the request's token is the caller's.
            if (failure is TaskCanceledException && ct.IsCancellationRequested)
                throw;

            throw new ToolReleaseIndexUnavailableException(
                $"{host} could not be read for {tool}'s releases: {failure.Message}", failure);
        }
    }

    private static Func<Stream, CancellationToken, Task<IEnumerable<string>>> Json(Func<JsonDocument, IEnumerable<string>> versions) =>
        async (content, ct) =>
        {
            using var document = await JsonDocument.ParseAsync(content, cancellationToken: ct);
            return [.. versions(document)];
        };

    internal static IEnumerable<string> ParseHashiCorpIndex(JsonDocument index) =>
        index.RootElement.GetProperty("versions").EnumerateObject().Select(version => version.Name);

    internal static IEnumerable<string> ParseOpenTofuIndex(JsonDocument index) =>
        index.RootElement.GetProperty("versions").EnumerateArray()
            .Select(version => version.GetProperty("id").GetString() ?? string.Empty);

    /// <summary>An <c>ls-refs</c> command for the tags that start with v, in git's pkt-line framing.</summary>
    private static HttpRequestMessage HelmTagsRequest()
    {
        var body = new MemoryStream();
        WritePacket(body, "command=ls-refs\n");
        body.Write("0001"u8);
        WritePacket(body, "ref-prefix refs/tags/v\n");
        body.Write("0000"u8);

        var request = new HttpRequestMessage(HttpMethod.Post, HelmRepository) { Content = new ByteArrayContent(body.ToArray()) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-git-upload-pack-request");
        request.Headers.Add("Git-Protocol", "version=2");
        return request;
    }

    internal static async Task<IEnumerable<string>> ParseHelmTagsAsync(Stream content, CancellationToken ct)
    {
        var reply = new MemoryStream();
        await content.CopyToAsync(reply, ct);

        // Helm 2 needs Tiller in the cluster, which the Worker never installs.
        return ParseGitTags(reply.ToArray()).Where(tag => Version.TryParse(tag, out var version) && version.Major >= 3);
    }

    /// <summary>
    /// The tag names in an <c>ls-refs</c> reply, without the leading v. Each packet is four hex digits of length, then
    /// <c>&lt;object id&gt; refs/tags/&lt;name&gt;</c>; <c>0000</c> ends the reply.
    /// </summary>
    internal static IEnumerable<string> ParseGitTags(ReadOnlySpan<byte> reply)
    {
        var tags = new List<string>();

        while (reply.Length >= 4)
        {
            if (!int.TryParse(Encoding.ASCII.GetString(reply[..4]), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var length))
                throw new InvalidDataException("The reply is not in git's pkt-line framing.");

            if (length == 0)
                break;

            if (length < 4 || length > reply.Length)
                throw new InvalidDataException($"A packet of {length} bytes does not fit the reply.");

            // An attribute such as peeled:<id> follows the name only where the command asked for it.
            var fields = Encoding.UTF8.GetString(reply[4..length]).TrimEnd('\n').Split(' ');
            var reference = fields.Length > 1 ? fields[1] : string.Empty;

            if (reference.StartsWith("refs/tags/v", StringComparison.Ordinal))
                tags.Add(reference["refs/tags/v".Length..]);

            reply = reply[length..];
        }

        return tags;
    }

    /// <summary>
    /// Stable releases only (three numbers, nothing after them), newest first. <see cref="Version"/> refuses
    /// "1.10.0-beta1" and orders 1.10 after 1.9.
    /// </summary>
    internal static IReadOnlyList<ToolReleaseModel> Stable(IEnumerable<string> versions) =>
        [.. versions
            .Select(text => (Text: text, Parsed: Version.TryParse(text, out var parsed) ? parsed : null))
            .Where(version => version.Parsed is { Build: >= 0, Revision: < 0 })
            .OrderByDescending(version => version.Parsed)
            .Select(version => new ToolReleaseModel(version.Text))];

    private static void WritePacket(Stream stream, string text)
    {
        var payload = Encoding.UTF8.GetBytes(text);
        stream.Write(Encoding.ASCII.GetBytes((payload.Length + 4).ToString("x4", CultureInfo.InvariantCulture)));
        stream.Write(payload);
    }
}
