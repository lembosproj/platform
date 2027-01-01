using Lembos.Integrations.Ci;

// What a team's pipeline runs to tell the platform about a build it pushed, or about a push that may have changed
// documentation. Inputs arrive as environment variables named after the wrapper's inputs (see PipelineInputs); the
// GitHub Actions, GitLab components and Azure Pipelines tasks and template beside this project are the wrappers.
//
//   Lembos.Integrations.Ci <command>
//
// Each command reads only the inputs it needs and names each one that is missing, so a wrapper for every command,
// as the GitHub Marketplace action is, declares none of them required.
//
// Exit codes: 0 when the platform took what the command says — for publish-artifact, newly or from an earlier run of
// the same build, and for refresh-documentation, whether or not the push touched any documentation — 1 when it refused
// or could not be reached, 2 when the inputs are incomplete or the command is unknown.
var inputs = PipelineInputs.FromProcess();
var report = new PipelineReport(inputs, Console.Out, Console.Error);

if (args is not [var command] || !PipelineCommands.All.Contains(command))
{
    var commands = string.Join(", ", PipelineCommands.All);

    // The GitHub Marketplace action passes its `command` input here as it was written.
    report.Failure(
        args is [var given]
            ? $"'{given}' is not a command. The commands are: {commands}."
            : $"Usage: Lembos.Integrations.Ci <command>, where the commands are: {commands}.",
        []);
    return 2;
}

var connection = PlatformConnection.Read(inputs);
var (run, incomplete) = Prepare(command);

if (connection is null || inputs.Problems.Count > 0)
{
    report.Failure($"{incomplete}: the inputs are incomplete.", inputs.Problems);
    return 2;
}

// Long enough for a cold platform behind a load balancer, short enough that a hung call fails the job rather than
// holding a runner until the CI system's own timeout.
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));

try
{
    await run(connection, cancellation.Token);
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

// The command's own inputs, read before anything is sent so that every missing one is named at once.
(Func<PlatformConnection, CancellationToken, Task> Run, string Incomplete) Prepare(string name)
{
    if (name == PipelineCommands.RefreshDocumentation)
    {
        var push = DocumentationRefresh.Read(inputs);
        return ((platform, token) => RefreshAsync(platform, push, token), "The documentation was not read again");
    }

    var publication = ArtifactPublication.Read(inputs);
    return ((platform, token) => PublishAsync(platform, publication, token), "The artifact was not published");
}

async Task PublishAsync(PlatformConnection platform, ArtifactPublication publication, CancellationToken token)
{
    var artifact = await ArtifactPublisher.PublishAsync(platform, publication, transport: null, token);

    report.Line($"{artifact.Coordinate} is registered to {artifact.Component} as artifact {artifact.Id} "
                + $"(first published {artifact.PublishedAt:u}).");
    report.Output("artifact-id", artifact.Id.ToString());
    report.Output("coordinate", artifact.Coordinate);
}

async Task RefreshAsync(PlatformConnection platform, DocumentationRefresh push, CancellationToken token)
{
    var changed = await ChangedFiles.OfAsync(push, Environment.CurrentDirectory, token);
    var pushed = $"{push.Repository} at {push.Ref}";

    report.Line(changed.WhyUnknown is { } why
        ? $"The files this push changed are not known: {why}. Everything read from {pushed} is asked for."
        : $"Files this push changed: {changed.Paths.Count}.");

    var reads = await DocumentationRefresher.RefreshAsync(platform, push, changed, transport: null, token);

    report.Line(reads == 0
        ? $"This push touched no documentation read from {pushed}, so nothing is read again."
        : $"Documentation reads asked for from {pushed}: {reads}.");
}
