using System.IO.Compression;
using System.Text;

namespace Lembos.Portal.Components.Platform.Credentials;

/// <summary>
/// The Lembos Teams app that a Teams admin uploads for the installation's bot (ADR019). It is the repository's
/// manifest, filled with the bot's app id and the Portal's origin, zipped with its two icons.
/// </summary>
/// <remarks>
/// It is built here rather than kept as a file to fill in by hand, because two of its values belong to the
/// installation. A package with the wrong bot id uploads without an error, and Teams never allows it to post. The three
/// files come from <c>integrations/teams</c> and are embedded unchanged, so what that folder's README says about them
/// is true of what ships.
/// </remarks>
internal static class TeamsAppPackage
{
    public const string FileName = "lembos-teams-app.zip";

    public const string ContentType = "application/zip";

    public const string Manifest = "manifest.json";

    /// <summary>The icons the manifest names, which Teams looks for beside it at the root of the zip.</summary>
    public static IReadOnlyList<string> Icons { get; } = ["color.png", "outline.png"];

    private const string ResourcePrefix = "Lembos.Portal.Components.TeamsApp.";

    /// <param name="appId">The bot's Entra application id. It is both the Teams app's id and its bot's id.</param>
    /// <param name="portal">
    /// Where the reader reached the Portal. The app's developer links point to its origin. Its host is the one domain
    /// that the app's cards open without a warning from Teams first.
    /// </param>
    public static byte[] Build(string appId, Uri portal)
    {
        var manifest = Encoding.UTF8.GetString(Read(Manifest))
            .Replace("{{APP_ID}}", appId, StringComparison.Ordinal)
            .Replace("{{PORTAL_URL}}", portal.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal)
            .Replace("{{PORTAL_HOST}}", portal.Host, StringComparison.Ordinal);

        using var buffer = new MemoryStream();

        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, Manifest, Encoding.UTF8.GetBytes(manifest));

            foreach (var icon in Icons)
                Add(zip, icon, Read(icon));
        }

        return buffer.ToArray();
    }

    private static void Add(ZipArchive zip, string name, byte[] content)
    {
        using var entry = zip.CreateEntry(name).Open();
        entry.Write(content);
    }

    private static byte[] Read(string file)
    {
        using var resource = typeof(TeamsAppPackage).Assembly.GetManifestResourceStream(ResourcePrefix + file)
            ?? throw new InvalidOperationException($"The Teams app's {file} is missing from this build.");

        using var copy = new MemoryStream();
        resource.CopyTo(copy);

        return copy.ToArray();
    }
}
