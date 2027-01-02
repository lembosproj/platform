// Writes THIRD-PARTY-NOTICES.txt: the notices of the software every image ships besides Lembos's own code. Run it
// through third-party-notices.sh or .cmd, which restore the services first.
//
// Apache 2.0, MIT and the other licences of what the images include allow redistribution on one condition: their
// notices go with the copy. The images hold every package the six projects restore, so the file is written from
// those restore graphs rather than kept by hand, and a dependency bump that adds a package adds its notice.
//
// The output carries no date, so running it again with nothing changed changes nothing.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

var root = Path.GetFullPath(args.Length > 0 ? args[0] : Directory.GetCurrentDirectory());

string[] services =
[
    "src/Orchestrator/Lembos.Orchestrator.Api",
    "src/Portal/Lembos.Portal.WebApp",
    "src/Identity/Lembos.Identity.Server",
    "src/Mcp/Lembos.Mcp.Server",
    "src/Worker/Lembos.Platform.Worker",
    "src/Setup/Lembos.Setup"
];

// ── The packages ──

var packages = new SortedDictionary<(string Id, string Version), string>(
    Comparer<(string Id, string Version)>.Create((a, b) =>
    {
        var byId = string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
        return byId != 0 ? byId : string.Compare(a.Version, b.Version, StringComparison.Ordinal);
    }));

foreach (var service in services)
{
    var assets = Path.Combine(root, service, "obj", "project.assets.json");
    if (!File.Exists(assets))
    {
        Console.Error.WriteLine(
            $"No restore graph at {assets}. Restore the services first (third-party-notices.sh does).");
        return 1;
    }

    using var graph = JsonDocument.Parse(File.ReadAllText(assets));
    var folder = graph.RootElement.GetProperty("packageFolders").EnumerateObject().First().Name;

    foreach (var library in graph.RootElement.GetProperty("libraries").EnumerateObject())
    {
        if (library.Value.GetProperty("type").GetString() != "package")
            continue;

        var at = library.Name.IndexOf('/');
        packages[(library.Name[..at], library.Name[(at + 1)..])] =
            Path.Combine(folder, library.Value.GetProperty("path").GetString()!);
    }
}

// The phosphor licence's permission text is the standard MIT text, which DispatchR's notice below uses as well.
var phosphor = File.ReadAllText(
    Path.Combine(root, "tests/Portal/Lembos.Portal.Components.Tests/Phosphor/LICENSE")).Trim();
var mitPermission = phosphor[phosphor.IndexOf("Permission is hereby granted", StringComparison.Ordinal)..];

// DispatchR's package carries no licence. Its repository does: MIT, at the commit the package was built from
// (https://github.com/hasanxdev/DispatchR/blob/8f81643a891c424f499e9d6ad1d9542c23b390e2/LICENSE).
var dispatchR = "MIT License\n\nCopyright (c) Hasan Arab Borzo\nAll rights reserved.\n\n" + mitPermission;

var licenceFile = new Regex(@"^licen[cs]e([-.][a-z]+)?(\.(md|txt))?$", RegexOptions.IgnoreCase);
var noticeFile = new Regex(@"^(notice|third-?party-?notices)", RegexOptions.IgnoreCase);

var rows = new List<(string Id, string Version, string Licence)>();
var licenceTexts = new Dictionary<string, List<string>>();
var packageNotices = new Dictionary<string, List<string>>();

foreach (var ((id, version), folder) in packages)
{
    var nuspec = Directory.EnumerateFiles(folder, "*.nuspec").FirstOrDefault();
    var metadata = nuspec is null ? [] : XDocument.Load(nuspec).Descendants().ToList();
    var license = metadata.FirstOrDefault(e => e.Name.LocalName == "license");
    var expression = license?.Attribute("type")?.Value == "expression" ? license.Value : null;
    var url = metadata.FirstOrDefault(e => e.Name.LocalName == "licenseUrl")?.Value;

    var file = license?.Attribute("type")?.Value == "file" ? Path.Combine(folder, license.Value) : null;
    // In name order: a directory lists in a different order on another file system, and CI must pick what a laptop did.
    file ??= Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal)
        .FirstOrDefault(path => licenceFile.IsMatch(Path.GetFileName(path)));
    var text = file is not null && File.Exists(file) ? Normalise(File.ReadAllText(file)) : null;

    if (id.StartsWith("DispatchR.", StringComparison.Ordinal))
        (expression, text) = ("MIT", dispatchR);

    rows.Add((id, version, expression ?? NameOf(text) ?? (url is null ? "see its package" : $"see {url}")));
    if (text is not null)
        Add(licenceTexts, text, $"{id} {version}");

    // Outside lib/, where a package keeps its assemblies, not notices about them.
    var assemblies = $"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}";
    var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
    foreach (var notice in files)
    {
        var name = Path.GetFileName(notice).Replace('_', '-');
        var extension = Path.GetExtension(notice).ToLowerInvariant();
        if (noticeFile.IsMatch(name) && extension is ".txt" or "" && !notice.Contains(assemblies))
            Add(packageNotices, Normalise(File.ReadAllText(notice)), $"{id} {version}");
    }
}

// ── The file ──

var output = new StringBuilder();
output.Append($"""
    Lembos — third-party notices
    ============================

    Lembos is licensed under the Apache License 2.0 (LICENSE, NOTICE). It includes and ships software from other
    people, under their own licences. Their notices are below, or in the files this one points to.

    Written by scripts/third-party-notices.sh from the restore graphs of the six projects an image is built from
    (Orchestrator, Portal, Identity, MCP, Worker, Setup). Run it again after changing a package.


    1. Code and assets copied into this repository
    ----------------------------------------------

    - Phosphor Icons 2.1.1 (MIT): the glyph paths in src/Shared/Lembos.Components/Icons/PhosphorGlyphs.cs. Its licence:


    """);
foreach (var line in phosphor.Split('\n'))
    output.Append(line.Length > 0 ? $"    {line.TrimEnd('\r')}\n" : "\n");

output.Append("""

    - Devicons and Devicon (MIT), the OpenTofu symbol (MPL-2.0) and the OCI logo: the vendor and product logos in
      src/Shared/Lembos.Components/wwwroot/brands/ and src/Identity/Lembos.Identity.Server/wwwroot/icons/devicons/.
      Their notices are the LICENSE files in those folders, served with them.

    - CodeMirror, Lezer, graphql-js and the other packages bundled into the Portal's code editor:
      src/Portal/Lembos.Portal.Components/wwwroot/js/codemirror.min.js.LICENSE.txt, served beside the bundle.

    - Mermaid, its diagram packages and the code they carry, drawing the Docs tab's diagrams:
      src/Portal/Lembos.Portal.Components/wwwroot/js/diagrams.min.js.LICENSE.txt, served beside the bundle.

    - RapiDoc and the packages it bundles: src/Portal/Lembos.Portal.Components/wwwroot/js/rapidoc-min.js.LICENSE.txt,
      served beside it.

    The product names and logos shown in the Portal are trademarks of their owners. Their use does not imply
    endorsement.


    2. .NET packages in the images
    ------------------------------


    """);

var idWidth = rows.Max(row => row.Id.Length) + 2;
var versionWidth = rows.Max(row => row.Version.Length) + 2;
output.Append($"{"Package".PadRight(idWidth)}{"Version".PadRight(versionWidth)}Licence\n");
output.Append(new string('-', idWidth + versionWidth + 30)).Append('\n');
foreach (var (id, version, licence) in rows)
    output.Append($"{id.PadRight(idWidth)}{version.PadRight(versionWidth)}{licence}\n");

output.Append("""


    3. Licence texts shipped with those packages
    --------------------------------------------

    Each text below is copied from the package it came with, and names the packages that carry it. A package that
    ships no licence file is under the licence the table names, whose standard text is at https://spdx.org/licenses/.

    """);
AppendTexts(licenceTexts);

output.Append("""


    4. Notices shipped inside those packages
    ----------------------------------------

    Some packages carry the notices of code they include themselves. Each is copied from its package, and names the
    packages that carry it.

    """);
AppendTexts(packageNotices);

var target = Path.Combine(root, "THIRD-PARTY-NOTICES.txt");
File.WriteAllText(target, output.ToString().TrimEnd() + "\n", new UTF8Encoding(false));
Console.WriteLine(
    $"{target}: {rows.Count} packages, {licenceTexts.Count} licence texts, {packageNotices.Count} package notices.");
return 0;

void AppendTexts(Dictionary<string, List<string>> texts)
{
    foreach (var (text, carriers) in texts.OrderBy(pair => pair.Value[0], StringComparer.OrdinalIgnoreCase))
    {
        var heading = string.Join(", ", carriers);
        output.Append($"\n{heading}\n{new string('=', Math.Min(heading.Length, 118))}\n\n{text}\n");
    }
}

static void Add(Dictionary<string, List<string>> texts, string text, string carrier)
{
    if (!texts.TryGetValue(text, out var carriers))
        texts[text] = carriers = [];
    carriers.Add(carrier);
}

// Line endings differ between packages built on Windows and elsewhere; the same text should read as the same text.
static string Normalise(string text) => text.Replace("\r\n", "\n").Trim();

// The licence a package names only through a file, read from that file's opening words.
static string? NameOf(string? text) => text switch
{
    null => null,
    _ when text.Contains("ChilliCream License 1.0", StringComparison.Ordinal) => "ChilliCream License 1.0",
    _ when text.Contains("Open Source Maintenance Fee", StringComparison.Ordinal)
        => "MIT, binaries under the OSMF EULA",
    _ when text.Contains("libgit2 is Copyright", StringComparison.Ordinal)
        => "MIT; libgit2: GPL-2.0 WITH linking exception",
    _ when text.TrimStart().StartsWith("Apache License", StringComparison.Ordinal) => "Apache-2.0",
    _ when Regex.IsMatch(text, @"^\s*(The )?MIT License", RegexOptions.IgnoreCase) => "MIT",
    _ => null
};
