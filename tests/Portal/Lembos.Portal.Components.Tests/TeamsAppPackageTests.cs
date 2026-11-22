using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Lembos.Portal.Components.Platform.Credentials;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The Teams app the TeamsBot credential's page hands a Teams admin to upload (ADR019): the bot's own, pointing at the
/// Portal it was downloaded from, with the icons the manifest names.
/// </summary>
[TestClass]
public class TeamsAppPackageTests
{
    private const string AppId = "55555555-5555-5555-5555-555555555555";

    private static readonly Uri Portal = new("https://portal.acme.test:8443/platform/credentials/teams?tab=audit");

    private static ZipArchive Open() => new(new MemoryStream(TeamsAppPackage.Build(AppId, Portal)), ZipArchiveMode.Read);

    private static string ManifestText(ZipArchive zip)
    {
        using var reader = new StreamReader(zip.GetEntry(TeamsAppPackage.Manifest)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static JsonNode Manifest(ZipArchive zip) => JsonNode.Parse(ManifestText(zip))!;

    // Why: Teams lets a bot post only through the app that names it; a package carrying another id uploads without
    // complaint, and every post after it is refused.
    [TestMethod]
    public void TheApp_IsTheBotsOwn()
    {
        using var zip = Open();

        var manifest = Manifest(zip);
        Assert.AreEqual(AppId, manifest["id"]!.GetValue<string>());
        Assert.AreEqual(AppId, manifest["bots"]![0]!["botId"]!.GetValue<string>());
    }

    // Why: the cards' "Open in Lembos" lead to the Portal, and Teams warns before opening a domain the app does not name;
    // filled from the page the reader is on, it names the Portal people actually reach, its port and path aside.
    [TestMethod]
    public void TheApp_PointsAtThePortal_ItWasDownloadedFrom()
    {
        using var zip = Open();

        var manifest = Manifest(zip);
        Assert.AreSequenceEqual(
            ["portal.acme.test"], manifest["validDomains"]!.AsArray().Select(domain => domain!.GetValue<string>()).ToList());
        Assert.AreEqual("https://portal.acme.test:8443", manifest["developer"]!["websiteUrl"]!.GetValue<string>());
        Assert.AreEqual("https://portal.acme.test:8443", manifest["developer"]!["privacyUrl"]!.GetValue<string>());
        Assert.AreEqual("https://portal.acme.test:8443", manifest["developer"]!["termsOfUseUrl"]!.GetValue<string>());
    }

    // Why: a placeholder left in is a manifest the admin center refuses, naming a field the admin never saw.
    [TestMethod]
    public void NoPlaceholder_IsLeft()
    {
        using var zip = Open();

        Assert.DoesNotContain("{{", ManifestText(zip));
    }

    // Why: Teams reads the icons the manifest names from beside it, at the root of the zip; one missing, or not an image,
    // refuses the upload.
    [TestMethod]
    public void TheIconsTheManifestNames_AreBesideIt()
    {
        using var zip = Open();

        var icons = Manifest(zip)["icons"]!.AsObject().Select(icon => icon.Value!.GetValue<string>()).ToList();
        Assert.AreSequenceEqual(
            [TeamsAppPackage.Manifest, .. icons], zip.Entries.Select(entry => entry.FullName).ToList(), SequenceOrder.InAnyOrder);

        foreach (var icon in icons)
        {
            using var image = zip.GetEntry(icon)!.Open();
            var signature = new byte[8];
            image.ReadExactly(signature);
            Assert.AreSequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, signature, icon);
        }
    }
}
