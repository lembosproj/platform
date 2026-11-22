using System.Text;
using Lembos.Platform.Worker.Tools.Execution;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// Stamps an instance's marks (<see cref="InstanceMark"/>) on every object a chart renders, as Helm's post-renderer.
/// Helm hands it the whole manifest and installs what it returns, so the marks are in what the release records and in
/// what the cluster holds (ADR012).
/// </summary>
/// <remarks>
/// <para>
/// <b>The Worker is its own post-renderer.</b> Its image has no shell to run a script with, and helm 4 takes a
/// post-renderer only as a plugin, so the Worker's own executable is the command. Started with <see cref="Command"/>,
/// it stamps standard input onto standard output and exits before anything else starts. Helm 3 is pointed at it
/// directly. Helm 4 reaches it through a plugin written into the step's own directory (<see cref="PluginFile"/>).
/// </para>
/// <para>
/// <b>Only each object's own labels.</b> Never a selector, which cannot change once an object is made, and never a
/// pod template, which would restart every workload the first time the marks appear. A list's items are each marked.
/// </para>
/// <para>
/// <b>Each document is read and written again</b>, keeping the comments helm writes above it (<c># Source:</c>), how
/// each value is quoted, and every line whole. Every render goes through it — a diff's, an install's — so two renders
/// of one chart read the same.
/// </para>
/// </remarks>
internal static class HelmPostRenderer
{
    /// <summary>The first argument that starts the Worker as a post-renderer rather than as a service.</summary>
    public const string Command = "post-render";

    /// <summary>The name helm 4 knows the post-renderer plugin by.</summary>
    public const string PluginName = "lembos-instance-mark";

    /// <summary>
    /// Stamps the labels <paramref name="arguments"/> name, each <c>key=value</c>, on the manifest read from
    /// <paramref name="input"/>, and writes it to <paramref name="output"/>. Returns nonzero where it cannot, which
    /// fails the helm command that asked: an object installed without its marks would be one that nothing could find.
    /// </summary>
    public static int Run(IReadOnlyList<string> arguments, TextReader input, TextWriter output, TextWriter error)
    {
        try
        {
            var labels = arguments
                .Select(argument => argument.Split('=', 2) is [{ Length: > 0 } key, var value]
                    ? new KeyValuePair<string, string>(key, value)
                    : throw new ArgumentException($"'{argument}' is not a label, written key=value."))
                .ToList();

            output.Write(Stamp(input.ReadToEnd(), labels));
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or YamlException)
        {
            error.WriteLine($"Lembos could not mark what the chart renders: {exception.Message}");
            return 1;
        }
    }

    /// <summary>The manifest with <paramref name="labels"/> on every object in it.</summary>
    internal static string Stamp(string manifest, IReadOnlyList<KeyValuePair<string, string>> labels)
    {
        var stamped = new StringBuilder();

        foreach (var document in Documents(manifest))
        {
            var (comments, body) = Preamble(document);

            stamped.Append("---\n").Append(comments);

            if (string.IsNullOrWhiteSpace(body))
                continue;

            var stream = new YamlStream();
            stream.Load(new StringReader(body));

            foreach (var loaded in stream.Documents)
            {
                Mark(loaded.RootNode, labels);
                stamped.Append(Written(loaded));
            }
        }

        return stamped.ToString();
    }

    /// <summary>
    /// The plugin helm 4 runs as the post-renderer: the Worker, started to stamp <paramref name="mark"/>.
    /// </summary>
    internal static string PluginFile(IReadOnlyList<string> command, InstanceMark mark)
    {
        var plugin = new StringBuilder()
            .Append("apiVersion: v1\n")
            .Append("type: postrenderer/v1\n")
            .Append($"name: {PluginName}\n")
            .Append("version: 1.0.0\n")
            .Append("runtime: subprocess\n")
            .Append("runtimeConfig:\n")
            .Append("  platformCommand:\n")
            .Append($"    - command: {Quoted(command[0])}\n")
            .Append("      args:\n");

        foreach (var argument in Arguments(command, mark))
            plugin.Append($"        - {Quoted(argument)}\n");

        return plugin.ToString();
    }

    /// <summary>What the Worker is started with after its own executable to stamp <paramref name="mark"/>.</summary>
    internal static IReadOnlyList<string> Arguments(IReadOnlyList<string> command, InstanceMark mark) =>
        [.. command.Skip(1), Command, .. mark.Labels.Select(label => $"{label.Key}={label.Value}")];

    /// <summary>
    /// How this process is started again as a post-renderer: its own executable, or <c>dotnet</c> and its assembly
    /// where it was started that way.
    /// </summary>
    internal static IReadOnlyList<string> SelfCommand()
    {
        var process = Environment.ProcessPath ?? throw new InvalidOperationException("The Worker cannot tell where it runs from.");

        return string.Equals(Path.GetFileNameWithoutExtension(process), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? [process, typeof(HelmPostRenderer).Assembly.Location]
            : [process];
    }

    private static void Mark(YamlNode node, IReadOnlyList<KeyValuePair<string, string>> labels)
    {
        if (node is not YamlMappingNode root)
            return;

        // A List's objects are its items, each marked as an object of its own would be.
        if (Child(root, "kind") is YamlScalarNode { Value: { } kind } && kind.EndsWith("List", StringComparison.Ordinal)
            && Child(root, "items") is YamlSequenceNode items)
        {
            foreach (var item in items)
                Mark(item, labels);

            return;
        }

        if (Child(root, "metadata") is not YamlMappingNode metadata)
            return;

        if (Child(metadata, "labels") is not YamlMappingNode existing)
        {
            existing = [];
            metadata.Children[new YamlScalarNode("labels")] = existing;
        }

        foreach (var (key, value) in labels)
            existing.Children[new YamlScalarNode(key)] = new YamlScalarNode(value);
    }

    private static YamlNode? Child(YamlMappingNode mapping, string key) =>
        mapping.Children.TryGetValue(new YamlScalarNode(key), out var child) ? child : null;

    /// <summary>
    /// One document as YAML, with every line kept whole however long. A wrapped value could be read back as a
    /// different value.
    /// </summary>
    private static string Written(YamlDocument document)
    {
        using var writer = new StringWriter();
        new YamlStream(document).Save(new Emitter(writer, new EmitterSettings().WithBestWidth(int.MaxValue)), assignAnchors: false);

        var written = writer.ToString().TrimEnd('\n', '\r');

        // The emitter closes a document with "..." where it thinks it must; the next document's "---" says so already.
        if (written.EndsWith("\n...", StringComparison.Ordinal))
            written = written[..^4];

        return written + "\n";
    }

    /// <summary>The manifest's documents, split where a line is the document separator.</summary>
    private static IEnumerable<string> Documents(string manifest)
    {
        var current = new StringBuilder();

        foreach (var line in manifest.Replace("\r\n", "\n").Split('\n'))
        {
            if (line == "---" || line.StartsWith("--- ", StringComparison.Ordinal))
            {
                if (current.Length > 0)
                    yield return current.ToString();

                current.Clear();
                continue;
            }

            current.Append(line).Append('\n');
        }

        if (current.ToString().Trim().Length > 0)
            yield return current.ToString();
    }

    /// <summary>A document's leading comments, kept as they are, and the YAML under them.</summary>
    private static (string Comments, string Body) Preamble(string document)
    {
        var lines = document.Split('\n');
        var leading = lines.TakeWhile(line => line.StartsWith('#') || line.Trim().Length == 0).Count();

        return (
            string.Concat(lines.Take(leading).Where(line => line.StartsWith('#')).Select(line => line + "\n")),
            string.Join('\n', lines.Skip(leading)));
    }

    private static string Quoted(string value) => $"'{value.Replace("'", "''")}'";
}
