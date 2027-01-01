using System.Text.RegularExpressions;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>
/// Each CI system's wrapper against the inputs the program reads. Nothing else connects the two: a CI system passes
/// an unmapped input nowhere and says nothing, and the program sees an empty variable.
/// </summary>
/// <remarks>
/// The Azure Pipelines task maps its inputs in code rather than in YAML, so AzureDevOpsTaskTests runs it instead.
/// </remarks>
[TestClass]
public partial class WrapperMetadataTests
{
    private const string GitHub = "GitHub";
    private const string GitHubEveryCommand = "GitHub, every command";
    private const string GitHubMarketplace = "GitHub Marketplace";
    private const string GitLab = "GitLab";
    private const string GitLabRefresh = "GitLab, refresh-documentation";
    private const string AzureDevOps = "AzureDevOps";

    private static readonly string Integrations = Path.Combine(AppContext.BaseDirectory, "Integrations");

    // What the GitLab templates take from the project's or group's CI/CD variables rather than as inputs.
    private static readonly string[] ConnectionVariables =
        ["LEMBOS_CLIENT_ID", "LEMBOS_PRIVATE_KEY", "LEMBOS_IDENTITY_URL", "LEMBOS_ORCHESTRATOR_URL"];

    /// <summary>One wrapper as these tests read it.</summary>
    /// <param name="Reference">How the file refers to an input's value.</param>
    /// <param name="Own">
    /// Inputs the wrapper uses itself rather than passing to the program, each with the variable it reaches instead,
    /// if any.
    /// </param>
    /// <param name="FromSettings">Variables taken from the CI system's settings rather than declared as inputs.</param>
    /// <param name="Script">Where the wrapper fetches fetch-ci.sh from, resolved against the test's copy.</param>
    /// <param name="ScriptHome">Where fetch-ci.sh is in what the wrapper is published with.</param>
    private sealed record Wrapper(
        string Text,
        IReadOnlyList<string> Inputs,
        Func<string, string> VariableFor,
        Func<string, string> Reference,
        IReadOnlyDictionary<string, string?> Own,
        IReadOnlyList<string> FromSettings,
        string Script,
        string ScriptHome);

    [GeneratedRegex(@"^inputs:\n((?:  .*\n|\n)*)", RegexOptions.Multiline)]
    private static partial Regex ActionInputs();

    [GeneratedRegex(@"^  ([a-z][a-z-]*):\s*$", RegexOptions.Multiline)]
    private static partial Regex ActionInputName();

    [GeneratedRegex(@"^outputs:\n((?:  .*\n|\n)*)", RegexOptions.Multiline)]
    private static partial Regex ActionOutputs();

    [GeneratedRegex(@"^  ([a-z][a-z-]*):\s*\n(?:    .*\n)*?    required: true\s*$", RegexOptions.Multiline)]
    private static partial Regex RequiredActionInput();

    [GeneratedRegex(@"^  inputs:\n((?:    .*\n|\n)*)", RegexOptions.Multiline)]
    private static partial Regex SpecInputs();

    [GeneratedRegex(@"^    ([a-z][a-z-]*):\s*$", RegexOptions.Multiline)]
    private static partial Regex SpecInputName();

    [GeneratedRegex(@"^parameters:\n((?:  .*\n|\n)*)", RegexOptions.Multiline)]
    private static partial Regex Parameters();

    [GeneratedRegex(@"^  - name: ([A-Za-z]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex ParameterName();

    [GeneratedRegex(@"^\s+(LEMBOS_[A-Z_]+): (.+)$", RegexOptions.Multiline)]
    private static partial Regex Variable();

    [GeneratedRegex(@"""\$GITHUB_ACTION_PATH/([^""]+)""")]
    private static partial Regex ActionScript();

    [GeneratedRegex(@"https://raw\.githubusercontent\.com/lembosproj/platform/\$LEMBOS_CI_VERSION/src/Integrations/(\S+)""")]
    private static partial Regex DownloadedScript();

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex WordBoundary();

    private static Wrapper Read(string wrapper)
    {
        switch (wrapper)
        {
            case GitHub:
                {
                    var text = File.ReadAllText(Path.Combine(Integrations, "GitHub", "publish-artifact", "action.yml"));
                    return new Wrapper(
                        text,
                        Names(ActionInputName(), ActionInputs().Match(text).Groups[1].Value),
                        PipelineInputs.VariableFor,
                        input => $"${{{{ inputs.{input} }}}}",
                        new Dictionary<string, string?>(),
                        [],
                        Path.Combine(Integrations, "GitHub", "publish-artifact", ActionScript().Match(text).Groups[1].Value),
                        Integrations);
                }
            case GitHubEveryCommand:
                {
                    var text = File.ReadAllText(Path.Combine(Integrations, "GitHub", "lembos-action", "action.yml"));
                    return new Wrapper(
                        text,
                        Names(ActionInputName(), ActionInputs().Match(text).Groups[1].Value),
                        PipelineInputs.VariableFor,
                        input => $"${{{{ inputs.{input} }}}}",
                        new Dictionary<string, string?>(),
                        [],
                        Path.Combine(Integrations, "GitHub", "lembos-action", ActionScript().Match(text).Groups[1].Value),
                        Integrations);
                }
            case GitHubMarketplace:
                {
                    var package = Path.Combine(MarketplacePackages.Directory, "github");
                    var text = File.ReadAllText(Path.Combine(package, "action.yml"));
                    return new Wrapper(
                        text,
                        Names(ActionInputName(), ActionInputs().Match(text).Groups[1].Value),
                        PipelineInputs.VariableFor,
                        input => $"${{{{ inputs.{input} }}}}",
                        new Dictionary<string, string?>(),
                        [],
                        Path.Combine(package, ActionScript().Match(text).Groups[1].Value),
                        package);
                }
            case GitLab:
                {
                    var text = File.ReadAllText(Path.Combine(Integrations, "GitLab", "templates", "publish-artifact.yml"));
                    return new Wrapper(
                        text,
                        Names(SpecInputName(), SpecInputs().Match(text).Groups[1].Value),
                        PipelineInputs.VariableFor,
                        input => $"$[[ inputs.{input} ]]",
                        new Dictionary<string, string?>
                        {
                            ["needs"] = null,
                            ["stage"] = null,
                            ["job-name"] = null,
                            ["image"] = null
                        },
                        ConnectionVariables,
                        Path.Combine(Integrations, DownloadedScript().Match(text).Groups[1].Value),
                        Integrations);
                }
            case GitLabRefresh:
                {
                    var text = File.ReadAllText(Path.Combine(Integrations, "GitLab", "templates", "refresh-documentation.yml"));
                    return new Wrapper(
                        text,
                        Names(SpecInputName(), SpecInputs().Match(text).Groups[1].Value),
                        PipelineInputs.VariableFor,
                        input => $"$[[ inputs.{input} ]]",
                        new Dictionary<string, string?> { ["stage"] = null, ["job-name"] = null, ["image"] = null },
                        ConnectionVariables,
                        Path.Combine(Integrations, DownloadedScript().Match(text).Groups[1].Value),
                        Integrations);
                }
            case AzureDevOps:
                {
                    var text = File.ReadAllText(Path.Combine(Integrations, "AzureDevOps", "publish-artifact.yml"));
                    return new Wrapper(
                        text,
                        Names(ParameterName(), Parameters().Match(text).Groups[1].Value),
                        parameter => PipelineInputs.VariableFor(WordBoundary().Replace(parameter, "-")),
                        parameter => $"${{{{ parameters.{parameter} }}}}",
                        new Dictionary<string, string?> { ["version"] = "LEMBOS_CI_VERSION", ["stepName"] = null },
                        [],
                        Path.Combine(Integrations, DownloadedScript().Match(text).Groups[1].Value),
                        Integrations);
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(wrapper), wrapper, null);
        }
    }

    private static IReadOnlyList<string> Names(Regex name, string block) =>
        [.. name.Matches(block).Select(match => match.Groups[1].Value)];

    private static Dictionary<string, string> Variables(string text) =>
        Variable().Matches(text).ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value.Trim());

    // Why: an input declared and not mapped is accepted by the CI system and dropped on the floor, so a team that
    // sets it gets a build registered without it and no word of why.
    [TestMethod]
    [DataRow(GitHub)]
    [DataRow(GitHubEveryCommand)]
    [DataRow(GitHubMarketplace)]
    [DataRow(GitLab)]
    [DataRow(GitLabRefresh)]
    [DataRow(AzureDevOps)]
    public void EveryInput_ReachesTheProgramUnderItsDerivedName(string name)
    {
        var wrapper = Read(name);
        var variables = Variables(wrapper.Text);

        Assert.IsTrue(wrapper.Inputs.Count >= 6, "The inputs were not found; the parsing here has drifted from the file.");
        foreach (var input in wrapper.Inputs)
        {
            var variable = wrapper.Own.TryGetValue(input, out var own) ? own : wrapper.VariableFor(input);
            if (variable is null)
                continue;

            Assert.IsTrue(variables.TryGetValue(variable, out var value), $"'{input}' is not passed as {variable}.");
            Assert.AreEqual(wrapper.Reference(input), value, $"{variable} does not carry '{input}'.");
        }
    }

    // Why: provenance is filled from the pipeline's context rather than asked of the team, so nothing but the
    // wrapper supplies it; a variable renamed on one side would make every publish fail as "required" in every
    // repository that uses it.
    [TestMethod]
    [DataRow(GitHub, PipelineCommands.PublishArtifact)]
    [DataRow(GitHubEveryCommand, PipelineCommands.PublishArtifact)]
    [DataRow(GitHubEveryCommand, PipelineCommands.RefreshDocumentation)]
    [DataRow(GitHubMarketplace, PipelineCommands.PublishArtifact)]
    [DataRow(GitHubMarketplace, PipelineCommands.RefreshDocumentation)]
    [DataRow(GitLab, PipelineCommands.PublishArtifact)]
    [DataRow(GitLabRefresh, PipelineCommands.RefreshDocumentation)]
    [DataRow(AzureDevOps, PipelineCommands.PublishArtifact)]
    public void TheWrapperSuppliesEverythingTheProgramRequires(string name, string command)
    {
        var wrapper = Read(name);
        var environment = Variables(wrapper.Text).Keys
            .Concat(wrapper.FromSettings)
            .ToDictionary(variable => variable, _ => (string?)"set", StringComparer.Ordinal);
        var inputs = new PipelineInputs(environment);

        PlatformConnection.Read(inputs);
        if (command == PipelineCommands.PublishArtifact)
            ArtifactPublication.Read(inputs);
        else
            DocumentationRefresh.Read(inputs);

        var missing = inputs.Problems.Where(problem => problem.Contains("is required", StringComparison.Ordinal));
        Assert.AreEqual(string.Empty, string.Join(Environment.NewLine, missing));
        foreach (var variable in wrapper.FromSettings)
            Assert.Contains(variable, wrapper.Text, $"The file does not tell its reader to set {variable}.");
    }

    // Why: the script has moved once already. A wrapper still pointing where it was fails only in a team's
    // pipeline, as a missing file or a 404, and only once a release carries it.
    [TestMethod]
    [DataRow(GitHub)]
    [DataRow(GitHubEveryCommand)]
    [DataRow(GitHubMarketplace)]
    [DataRow(GitLab)]
    [DataRow(GitLabRefresh)]
    [DataRow(AzureDevOps)]
    public void TheWrapperFetchesTheScriptFromWhereItIs(string name)
    {
        var wrapper = Read(name);

        Assert.AreEqual(
            Path.GetFullPath(Path.Combine(wrapper.ScriptHome, "fetch-ci.sh")),
            Path.GetFullPath(wrapper.Script));
        Assert.IsTrue(File.Exists(wrapper.Script), $"{wrapper.Script} does not exist.");
    }

    // Why: a wrapper that does not say what was pushed would read nothing again, or everything on every push, and the
    // step would still succeed. Only the values a team may give are inputs, so nothing else notices.
    [TestMethod]
    [DataRow(GitHubEveryCommand)]
    [DataRow(GitHubMarketplace)]
    [DataRow(GitLabRefresh)]
    public void TheWrapperSaysWhatWasPushed_WithNoInputGiven(string name)
    {
        // Given
        var wrapper = Read(name);
        var environment = Variables(wrapper.Text)
            .Where(variable => !variable.Value.Contains("inputs.", StringComparison.Ordinal))
            .ToDictionary(variable => variable.Key, variable => (string?)variable.Value, StringComparer.Ordinal);

        // When
        var push = DocumentationRefresh.Read(new PipelineInputs(environment));

        // Then
        string?[] said = [push.Repository, push.Ref, push.Before, push.After];
        Assert.IsTrue(said.All(value => !string.IsNullOrEmpty(value)), string.Join(", ", said));
    }

    // Why: the action for every command and the single-command action that workflows use from this repository are
    // the same publish-artifact step written twice. An input or an output added to one only is a step a team cannot
    // move between them without losing it, and a requirement left on the action for every command makes every other
    // command demand it too.
    [TestMethod]
    public void TheActionForEveryCommand_TakesTheSingleCommandActionsInputsAndOutputs()
    {
        string[] others = ["command", "ref", "changed-files"];
        var single = Read(GitHub);
        var every = Read(GitHubEveryCommand);

        CollectionAssert.AreEquivalent(single.Inputs.Concat(others).ToList(), every.Inputs.ToList());
        CollectionAssert.AreEquivalent(
            Names(ActionInputName(), ActionOutputs().Match(single.Text).Groups[1].Value).ToList(),
            Names(ActionInputName(), ActionOutputs().Match(every.Text).Groups[1].Value).ToList());
        CollectionAssert.AreEqual(
            new[] { "command" },
            RequiredActionInput().Matches(ActionInputs().Match(every.Text).Groups[1].Value)
                .Select(match => match.Groups[1].Value).ToList());
        Assert.Contains(@"""$LEMBOS_PROGRAM"" ""$LEMBOS_COMMAND""", every.Text);
        Assert.Contains(@"""$LEMBOS_PROGRAM"" publish-artifact", single.Text);
    }
}
