using Lembos.Integrations.Ci;

// What a team's pipeline runs to register a build with the platform. Inputs arrive as environment variables named
// after the wrapper's inputs (see PipelineInputs); the GitHub Actions, GitLab component and Azure Pipelines task and
// template beside this project are the wrappers.
//
//   Lembos.Integrations.Ci <command>
//
// Each command reads only the inputs it needs and names each one that is missing, so a wrapper for every command,
// as the GitHub Marketplace action is, declares none of them required.
//
// Exit codes: 0 when the platform holds the artifact — newly or from an earlier run of the same build — 1 when it
// refused or could not be reached, 2 when the inputs are incomplete or the command is unknown.
string[] commands = ["publish-artifact"];

var inputs = PipelineInputs.FromProcess();
var report = new PipelineReport(inputs, Console.Out, Console.Error);

if (args is not [var command] || !commands.Contains(command))
{
    // The GitHub Marketplace action passes its `command` input here as it was written.
    report.Failure(
        args is [var given]
            ? $"'{given}' is not a command. The commands are: {string.Join(", ", commands)}."
            : $"Usage: Lembos.Integrations.Ci <command>, where the commands are: {string.Join(", ", commands)}.",
        []);
    return 2;
}

var connection = PlatformConnection.Read(inputs);
var publication = ArtifactPublication.Read(inputs);

if (connection is null || inputs.Problems.Count > 0)
{
    report.Failure("The artifact was not published: the inputs are incomplete.", inputs.Problems);
    return 2;
}

// Long enough for a cold platform behind a load balancer, short enough that a hung call fails the job rather than
// holding a runner until the CI system's own timeout.
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));

try
{
    var artifact = await ArtifactPublisher.PublishAsync(connection, publication, transport: null, cancellation.Token);

    report.Line($"{artifact.Coordinate} is registered to {artifact.Component} as artifact {artifact.Id} "
                + $"(first published {artifact.PublishedAt:u}).");
    report.Output("artifact-id", artifact.Id.ToString());
    report.Output("coordinate", artifact.Coordinate);
    return 0;
}
catch (PipelineFailure failure)
{
    report.Failure(failure.Message, failure.Details);
    return 1;
}
catch (OperationCanceledException)
{
    report.Failure($"The platform did not answer within two minutes ({connection.OrchestratorUrl}).", []);
    return 1;
}
