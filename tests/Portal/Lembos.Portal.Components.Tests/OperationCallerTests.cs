using System.Text.RegularExpressions;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// That every operation in the client has somebody calling it.
/// </summary>
/// <remarks>
/// ADR017: a page fetches nothing it does not display, and an operation with no page is the degenerate case of
/// that. Each one still costs generated code, and its presence says a screen exists that does not — sixteen of
/// them had accumulated before anything checked.
/// <para>
/// Read from source rather than from the assemblies, because the callers are spread across the Portal, its
/// host, the Worker and the program CI pipelines run, and a generated operation is reached as <c>client.Name</c> in every one of them. A
/// member elsewhere that happens to share an operation's name would hide it from this check; nothing here
/// would make it fail falsely.
/// </para>
/// </remarks>
[TestClass]
public partial class OperationCallerTests
{
    private static readonly string[] Clients = ["Public", "Internal"];

    private static readonly string[] Callers =
    [
        "src/Portal/Lembos.Portal.Components",
        "src/Portal/Lembos.Portal.WebApp",
        "src/Worker/Lembos.Platform.Worker",
        "src/Integrations/Lembos.Integrations.Ci"
    ];

    [GeneratedRegex(@"^(?:query|mutation|subscription)\s+(\w+)", RegexOptions.Multiline)]
    private static partial Regex OperationName();

    [TestMethod]
    public void EveryOperation_HasACaller()
    {
        var root = RepositoryRoot();

        var operations = Clients
            .SelectMany(client => Directory.EnumerateFiles(
                Path.Combine(root, "src", "Orchestrator", "Lembos.Orchestrator.GraphQL.Client", client, "Operations"),
                "*.graphql"))
            .SelectMany(file => OperationName().Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value))
            .ToList();

        var source = string.Join('\n', Callers
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText));

        var uncalled = operations
            .Where(operation => !Regex.IsMatch(source, $@"\.{operation}\b"))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.IsNotEmpty(operations, "No operations were found; the documents have moved and this check sees nothing.");
        Assert.IsEmpty(uncalled,
            $"Nothing calls {string.Join(", ", uncalled)}. Wire it to the page that needs it, or delete it.");
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "contracts")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
