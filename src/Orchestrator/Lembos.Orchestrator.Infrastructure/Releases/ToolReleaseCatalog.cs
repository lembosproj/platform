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
/// </remarks>
internal sealed class ToolReleaseCatalog(IHttpClientFactory clients, IMemoryCache cache) : IToolReleaseCatalog
{
    public const string HttpClientName = "tool-releases";

    /// <summary>Every Terraform version HashiCorp shipped, with its builds; only the version names are read.</summary>
    internal static readonly Uri TerraformIndex = new("https://releases.hashicorp.com/terraform/index.json");

    /// <summary>Helm's releases, newest first. One page holds the whole 3.x line.</summary>
    internal static readonly Uri HelmReleaseResolver = new("https://api.github.com/repos/helm/helm/releases?per_page=100");

    /// <summary>
    /// OpenTofu's tags, newest first. Tags are read, not releases, because each release lists every package of every
    /// platform. One page reaches back to 1.7.
    /// </summary>
    internal static readonly Uri OpenTofuTags = new("https://api.github.com/repos/opentofu/opentofu/tags?per_page=100");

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
            BlueprintToolType.Terraform => await ReadAsync(tool, TerraformIndex, ParseHashiCorpIndex, ct),
            BlueprintToolType.Helm => await ReadAsync(tool, HelmReleaseResolver, ParseGitHubReleases, ct),
            BlueprintToolType.OpenTofu => await ReadAsync(tool, OpenTofuTags, ParseGitHubTags, ct),
            _ => []
        };

        cache.Set(key, releases, Lifetime);
        return releases;
    }

    private async Task<IReadOnlyList<ToolReleaseModel>> ReadAsync(
        BlueprintToolType tool,
        Uri index,
        Func<JsonDocument, IEnumerable<string>> versions,
        CancellationToken ct)
    {
        using var client = clients.CreateClient(HttpClientName);

        try
        {
            using var response = await client.GetAsync(index, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!response.IsSuccessStatusCode)
            {
                throw new ToolReleaseIndexUnavailableException(
                    $"{index.Host} answered {(int)response.StatusCode} {response.ReasonPhrase} for {tool}'s releases.");
            }

            await using var content = await response.Content.ReadAsStreamAsync(ct);
            using var document = await JsonDocument.ParseAsync(content, cancellationToken: ct);

            return Stable(versions(document));
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Including a timeout, which HttpClient reports as a cancellation; the caller's own cancellation
            // is not one of these, because the request's token is the caller's.
            if (failure is TaskCanceledException && ct.IsCancellationRequested)
                throw;

            throw new ToolReleaseIndexUnavailableException(
                $"{index.Host} could not be read for {tool}'s releases: {failure.Message}", failure);
        }
    }

    internal static IEnumerable<string> ParseHashiCorpIndex(JsonDocument index) =>
        index.RootElement.GetProperty("versions").EnumerateObject().Select(version => version.Name);

    /// <summary>The tags of GitHub releases that are neither drafts nor pre-releases, without the leading v.</summary>
    internal static IEnumerable<string> ParseGitHubReleases(JsonDocument releases) =>
        releases.RootElement.EnumerateArray()
            .Where(release => !Flag(release, "draft") && !Flag(release, "prerelease"))
            .Select(release => release.GetProperty("tag_name").GetString() ?? string.Empty)
            .Select(tag => tag.StartsWith('v') ? tag[1..] : tag);

    /// <summary>A repository's tag names, without the leading v. <see cref="Stable"/> removes pre-releases.</summary>
    internal static IEnumerable<string> ParseGitHubTags(JsonDocument tags) =>
        tags.RootElement.EnumerateArray()
            .Select(tag => tag.GetProperty("name").GetString() ?? string.Empty)
            .Select(name => name.StartsWith('v') ? name[1..] : name);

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

    private static bool Flag(JsonElement release, string name) =>
        release.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
