using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>A token to read the directory with, from the Orchestrator's broker (ADR010, ADR018).</summary>
internal interface IDirectoryCredentials
{
    /// <param name="organization">
    /// For GitHub, the organisation whose members are read. Null for every other directory.
    /// </param>
    /// <exception cref="DirectoryCredentialRefusedException">When nothing could be issued, saying why.</exception>
    Task<string> TokenAsync(string? organization, CancellationToken cancellationToken);
}

internal sealed class DirectoryCredentials(IOrchestratorInternalClient orchestrator) : IDirectoryCredentials
{
    public async Task<string> TokenAsync(string? organization, CancellationToken cancellationToken)
    {
        var result = await orchestrator.IssueDirectoryToken.ExecuteAsync(organization, cancellationToken);

        // A refusal is the Orchestrator's answer, not a fault in reaching it: no credential named, or one its provider
        // turned down. Retrying a minute later finds the same answer, so it is told apart from a transport failure.
        if (result.Refusals(data => data.IssueDirectoryCredential) is { Count: > 0 } errors)
            throw new DirectoryCredentialRefusedException(errors[0].Message);

        return result.Data?.IssueDirectoryCredential.TokenAccess?.Token is { Length: > 0 } token
            ? token
            : throw new DirectoryCredentialRefusedException("The broker issued nothing to read the directory with.");
    }
}

/// <summary>
/// The broker would not issue a token to read the directory: no credential is named for it, or its provider refused
/// the one that is.
/// </summary>
internal sealed class DirectoryCredentialRefusedException(string message) : Exception(message);
