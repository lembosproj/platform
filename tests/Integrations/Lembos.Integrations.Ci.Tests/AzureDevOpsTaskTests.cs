using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>
/// The Azure Pipelines tasks, run under Node as the agent runs them: their inputs against the program's, and their
/// download against a stand-in registry.
/// </summary>
/// <remarks>
/// The tasks map their inputs in code rather than in YAML, so the mapping is read by running it: given every input of
/// task.json as the agent passes it, the environment it hands the program is held to the rule the other wrappers are.
/// The code is the same for every task, so what does not depend on the task's inputs is tested on one.
/// </remarks>
[TestClass]
public partial class AzureDevOpsTaskTests
{
    private const string Publish = "PublishArtifact";
    private const string Refresh = "RefreshDocumentation";

    private static readonly string Extension =
        Path.Combine(AppContext.BaseDirectory, "Integrations", "AzureDevOps", "extension");

    // Calls one of the task's exports and writes what it returns, so a test reads the task's answer, not a copy of it.
    private const string Harness = """
        const task = require(process.argv[2]);
        const environment = { ...process.env };
        if (process.argv[3] === 'environment') {
          console.log(JSON.stringify(task.programEnvironment(environment)));
        } else if (process.argv[3] === 'command') {
          console.log(task.command);
        } else {
          const [platform, arch] = process.argv[4].split('/');
          task.fetchProgram(environment, { version: process.argv[3], platform, arch })
            .then(file => console.log(`path=${file}`), error => { console.error(error.message); process.exit(2); });
        }
        """;

    // Set by the CI systems the task reads, and so by whatever runs these tests; each case sets its own.
    private static readonly string[] Inherited =
        ["BUILD_REPOSITORY_URI", "BUILD_SOURCEVERSION", "BUILD_SOURCEBRANCH", "BUILD_BUILDID", "SYSTEM_COLLECTIONURI",
         "SYSTEM_TEAMPROJECT", "AGENT_TOOLSDIRECTORY", "AGENT_TEMPDIRECTORY", "TF_BUILD"];

    // The pipeline's own variables, as the agent sets them for every task.
    private static readonly Dictionary<string, string> Pipeline = new()
    {
        ["BUILD_REPOSITORY_URI"] = "https://acme@dev.azure.com/acme/Order%20Service/_git/order-api",
        ["BUILD_SOURCEVERSION"] = "4f2c1e0",
        ["BUILD_SOURCEBRANCH"] = "refs/heads/main",
        ["BUILD_BUILDID"] = "42",
        ["SYSTEM_COLLECTIONURI"] = "https://dev.azure.com/acme/",
        ["SYSTEM_TEAMPROJECT"] = "Order Service"
    };

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex WordBoundary();

    [GeneratedRegex(@"^  - name: ([A-Za-z]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex TemplateParameter();

    private static string VariableFor(string input) => PipelineInputs.VariableFor(WordBoundary().Replace(input, "-"));

    private static IReadOnlyList<string> TaskInputs(string task)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Extension, task, "task.json")));
        return [.. manifest.RootElement.GetProperty("inputs").EnumerateArray().Select(input => input.GetProperty("name").GetString()!)];
    }

    private static Task<(int ExitCode, string Output, string Error)> RunAsync(
        IReadOnlyDictionary<string, string> variables, params string[] arguments) =>
        RunTaskAsync(Publish, variables, arguments);

    private static async Task<(int ExitCode, string Output, string Error)> RunTaskAsync(
        string task, IReadOnlyDictionary<string, string> variables, params string[] arguments)
    {
        var node = FindNode();
        if (node is null)
            Assert.Inconclusive("Node is not on this host's PATH; the agent runs the task under Node.");

        var harness = Path.Combine(Directory.CreateTempSubdirectory("lembos-task-").FullName, "harness.js");
        await File.WriteAllTextAsync(harness, Harness);

        var start = new ProcessStartInfo(node!)
        {
            ArgumentList = { harness, Path.Combine(Extension, task, "index.js") },
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        foreach (var name in Inherited.Concat(start.Environment.Keys.Where(key => key.StartsWith("LEMBOS_", StringComparison.Ordinal)
                                                                                 || key.StartsWith("INPUT_", StringComparison.Ordinal))).ToList())
            start.Environment.Remove(name);
        foreach (var (name, value) in variables)
            start.Environment[name] = value;

        try
        {
            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output, await error);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(harness)!, recursive: true);
        }
    }

    private static string? FindNode()
    {
        var name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }

    private static async Task<Dictionary<string, string>> ProgramEnvironmentAsync(
        IReadOnlyDictionary<string, string> inputs, string task = Publish)
    {
        var variables = new Dictionary<string, string>(Pipeline);
        foreach (var (input, value) in inputs)
            variables[$"INPUT_{input.ToUpperInvariant()}"] = value;

        var (exitCode, output, error) = await RunTaskAsync(task, variables, "environment");
        Assert.AreEqual(0, exitCode, error);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(output)!;
    }

    // Why: an input declared and not mapped is accepted by Azure Pipelines and dropped on the floor, so a team that
    // sets it gets a build registered without it and no word of why.
    [TestMethod]
    [DataRow(Publish)]
    [DataRow(Refresh)]
    public async Task EveryInput_ReachesTheProgramUnderItsDerivedName(string task)
    {
        // Given
        var inputs = TaskInputs(task).ToDictionary(input => input, input => $"the value of {input}");
        Assert.IsTrue(inputs.Count >= 8, "The inputs were not found; task.json has changed shape.");

        // When
        var environment = await ProgramEnvironmentAsync(inputs, task);

        // Then
        foreach (var (input, value) in inputs)
            Assert.AreEqual(value, environment.GetValueOrDefault(VariableFor(input)), $"'{input}' is not passed as {VariableFor(input)}.");
    }

    // Why: provenance is filled from the pipeline rather than asked of the team, so nothing but the task supplies it;
    // a variable renamed on one side would make every publish fail as "required" in every pipeline that uses it.
    [TestMethod]
    public async Task TheTaskSuppliesEverythingTheProgramRequires()
    {
        // Given
        var inputs = TaskInputs(Publish).ToDictionary(input => input, _ => "set");

        // When
        var environment = await ProgramEnvironmentAsync(inputs);

        // Then
        var read = new PipelineInputs(environment.ToDictionary(pair => pair.Key, pair => (string?)pair.Value));
        PlatformConnection.Read(read);
        ArtifactPublication.Read(read);
        var missing = read.Problems.Where(problem => problem.Contains("is required", StringComparison.Ordinal));
        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, missing));
    }

    // Why: the tasks share their code, and the task's name alone picks the command. One left out of that list would run
    // the program with no command in every pipeline that uses it.
    [TestMethod]
    [DataRow(Publish, PipelineCommands.PublishArtifact)]
    [DataRow(Refresh, PipelineCommands.RefreshDocumentation)]
    public async Task EachTask_RunsItsOwnCommand(string task, string command)
    {
        // When
        var (exitCode, output, error) = await RunTaskAsync(task, new Dictionary<string, string>(), "command");

        // Then
        Assert.AreEqual(0, exitCode, error);
        Assert.AreEqual(command, output.Trim());
    }

    // Why: Azure Pipelines does not say which commit was there before a push. The branch must be the whole ref:
    // Build.SourceBranchName is only its last part, so release/1.2 would be read as 1.2.
    [TestMethod]
    public async Task WithNoInputs_TheRefreshTask_NamesTheRunsRepositoryAndWholeRef_AndNoFiles()
    {
        // Given
        var inputs = new Dictionary<string, string> { ["clientId"] = "sa-ci" };

        // When
        var environment = await ProgramEnvironmentAsync(inputs, Refresh);

        // Then
        var push = DocumentationRefresh.Read(
            new PipelineInputs(environment.ToDictionary(pair => pair.Key, pair => (string?)pair.Value)));
        Assert.AreEqual("https://dev.azure.com/acme/Order%20Service/_git/order-api", push.Repository);
        Assert.AreEqual("refs/heads/main", push.Ref);
        Assert.IsNull(push.ChangedFiles);
        Assert.IsNull(push.Before);
    }

    [TestMethod]
    public async Task ProvenanceIsTheRunsOwn_WithoutTheOrganisationAsAUserName()
    {
        // When
        var environment = await ProgramEnvironmentAsync(new Dictionary<string, string>());

        // Then
        Assert.AreEqual("https://dev.azure.com/acme/Order%20Service/_git/order-api", environment["LEMBOS_SOURCE_REPOSITORY"]);
        Assert.AreEqual("4f2c1e0", environment["LEMBOS_SOURCE_COMMIT"]);
        Assert.AreEqual("refs/heads/main", environment["LEMBOS_SOURCE_REF"]);
        Assert.AreEqual("https://dev.azure.com/acme/Order%20Service/_build/results?buildId=42", environment["LEMBOS_BUILD_REF"]);
    }

    // Why: a classic release pipeline is not a build and has no Build.Repository.Uri. The task gave the program an empty
    // repository even where the pipeline named one itself, so a release pipeline could never publish.
    [TestMethod]
    public async Task WhereAzureGivesNoProvenance_ThePipelinesOwnVariablesAreKept()
    {
        // Given
        var variables = new Dictionary<string, string>
        {
            ["LEMBOS_SOURCE_REPOSITORY"] = "https://github.com/acme/order-api",
            ["LEMBOS_SOURCE_COMMIT"] = "9a8b7c6",
            ["BUILD_SOURCEBRANCH"] = "refs/heads/main"
        };

        // When
        var (exitCode, output, error) = await RunAsync(variables, "environment");

        // Then
        Assert.AreEqual(0, exitCode, error);
        var environment = JsonSerializer.Deserialize<Dictionary<string, string>>(output)!;
        Assert.AreEqual("https://github.com/acme/order-api", environment["LEMBOS_SOURCE_REPOSITORY"]);
        Assert.AreEqual("9a8b7c6", environment["LEMBOS_SOURCE_COMMIT"]);
        Assert.AreEqual("refs/heads/main", environment["LEMBOS_SOURCE_REF"]);
    }

    // Why: provenance is what the run says about itself. A variable the pipeline set may not replace it where Azure
    // gives one, or a pipeline could record a build as coming from another repository.
    [TestMethod]
    public async Task WhereAzureGivesProvenance_ItWinsOverThePipelinesVariables()
    {
        // Given
        var variables = new Dictionary<string, string>(Pipeline)
        {
            ["LEMBOS_SOURCE_REPOSITORY"] = "https://github.com/someone/else"
        };

        // When
        var (exitCode, output, error) = await RunAsync(variables, "environment");

        // Then
        Assert.AreEqual(0, exitCode, error);
        var environment = JsonSerializer.Deserialize<Dictionary<string, string>>(output)!;
        Assert.AreEqual("https://dev.azure.com/acme/Order%20Service/_git/order-api", environment["LEMBOS_SOURCE_REPOSITORY"]);
    }

    // Why: the defaults name a variable group's variables. Left unlinked, the agent passes "$(LEMBOS_CLIENT_ID)" as it
    // is written, and the program would send it to Identity as a client id instead of naming the input as missing.
    [TestMethod]
    public async Task AVariableThePipelineDoesNotDefine_ArrivesEmpty()
    {
        // When
        var environment = await ProgramEnvironmentAsync(new Dictionary<string, string> { ["clientId"] = "$(LEMBOS_CLIENT_ID)" });

        // Then
        Assert.AreEqual(string.Empty, environment["LEMBOS_CLIENT_ID"]);
    }

    // Why: the agent passes the private key as INPUT_PRIVATEKEY too. Passed on as well, the key would sit in the
    // program's environment twice, once under a name nothing in it reads.
    [TestMethod]
    public async Task TheAgentsOwnNamesForTheInputs_AreNotPassedOn()
    {
        // When
        var environment = await ProgramEnvironmentAsync(new Dictionary<string, string> { ["privateKey"] = "a key" });

        // Then
        Assert.AreEqual("a key", environment["LEMBOS_PRIVATE_KEY"]);
        Assert.IsFalse(environment.Keys.Any(name => name.StartsWith("INPUT_", StringComparison.Ordinal)));
    }

    // Why: the task and the steps template are two ways to the same step. An input added to one only is a step that
    // a team cannot move between them without losing it.
    [TestMethod]
    public void TheTaskAndTheTemplate_TakeTheSameInputs()
    {
        var template = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Integrations", "AzureDevOps", "publish-artifact.yml"));
        string[] templateOnly = ["version", "stepName"];
        var parameters = TemplateParameter().Matches(template).Select(match => match.Groups[1].Value).Except(templateOnly);

        CollectionAssert.AreEquivalent(parameters.ToList(), TaskInputs(Publish).ToList());
    }

    [TestMethod]
    [DataRow("linux/x64", "lembos-ci-linux-x64")]
    [DataRow("linux/arm64", "lembos-ci-linux-arm64")]
    [DataRow("win32/x64", "lembos-ci-win-x64.exe")]
    [DataRow("win32/arm64", "lembos-ci-win-arm64.exe")]
    public async Task EachAgentPlatform_GetsTheFileBuiltForIt(string platform, string file)
    {
        // Given
        using var registry = new StandInRegistry();
        var cache = Directory.CreateTempSubdirectory("lembos-task-cache-").FullName;

        try
        {
            // When
            var (exitCode, output, error) = await RunAsync(
                new Dictionary<string, string> { ["LEMBOS_CI_REGISTRY"] = registry.Url, ["AGENT_TOOLSDIRECTORY"] = cache },
                "0.3.0", platform);

            // Then
            Assert.AreEqual(0, exitCode, error);
            var path = output.Trim()["path=".Length..];
            Assert.AreEqual(Path.Combine(cache, "lembos-ci", "0.3.0", file), path);
            CollectionAssert.AreEqual(registry.Files[file], await File.ReadAllBytesAsync(path));
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }
    }

    [TestMethod]
    public async Task AnUnsupportedPlatform_IsRefusedBeforeAnyDownload()
    {
        // Given
        using var registry = new StandInRegistry();

        // When
        var (exitCode, _, error) = await RunAsync(
            new Dictionary<string, string> { ["LEMBOS_CI_REGISTRY"] = registry.Url }, "0.3.0", "darwin/arm64");

        // Then
        Assert.AreEqual(2, exitCode);
        StringAssert.Contains(error, "this agent is darwin/arm64");
        Assert.AreEqual(0, registry.Requests);
    }

    // Why: the digest is the only thing tying the file a job runs to the release the task came with. A download that
    // does not hash to it must never be left where the next step would run it.
    [TestMethod]
    public async Task ADownloadThatDoesNotMatchItsDigest_IsRefusedAndNotKept()
    {
        // Given
        using var registry = new StandInRegistry { Tampered = true };
        var cache = Directory.CreateTempSubdirectory("lembos-task-cache-").FullName;

        try
        {
            // When
            var (exitCode, _, error) = await RunAsync(
                new Dictionary<string, string> { ["LEMBOS_CI_REGISTRY"] = registry.Url, ["AGENT_TOOLSDIRECTORY"] = cache },
                "0.3.0", "linux/x64");

            // Then
            Assert.AreEqual(2, exitCode);
            StringAssert.Contains(error, "does not match its digest");
            Assert.IsFalse(File.Exists(Path.Combine(cache, "lembos-ci", "0.3.0", "lembos-ci-linux-x64")));
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }
    }
}
