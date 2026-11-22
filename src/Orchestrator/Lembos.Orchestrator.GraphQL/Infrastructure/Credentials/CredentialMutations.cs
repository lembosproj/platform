using DispatchR;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Credentials;

/// <remarks>
/// A secret goes in and never comes back. The returned model says who the credential authenticates as, what it is
/// used for and when the secret was written. Only the audited issue fields for machines return the secret.
/// </remarks>
[MutationType]
public static partial class CredentialMutations
{
    /// <summary>
    /// Registers how the platform proves who it is, and optionally the first type of source the credential opens.
    /// </summary>
    [Operation<RegisterCredentialCommand>]
    public static async Task<CredentialModel?> RegisterCredentialAsync(
        RegisterCredentialCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<RegisterCredentialCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RenameCredentialCommand>]
    public static async Task<CredentialModel?> RenameCredentialAsync(
        RenameCredentialCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameCredentialCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateCredentialDescriptionCommand>]
    public static async Task<CredentialModel?> UpdateCredentialDescriptionAsync(
        UpdateCredentialDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateCredentialDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Replaces the secret together with who it authenticates as, and checks every use of it again.</summary>
    [Operation<RotateCredentialCommand>]
    public static async Task<CredentialModel?> RotateCredentialAsync(
        RotateCredentialCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RotateCredentialCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeCredentialOwnerCommand>]
    public static async Task<CredentialModel?> ChangeCredentialOwnerAsync(
        ChangeCredentialOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeCredentialOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Sets where the credential opens one type of source. No prefixes stops it opening that type.</summary>
    [Operation<ReplaceCredentialSourceAccessCommand>]
    public static async Task<CredentialModel?> ReplaceCredentialSourceAccessAsync(
        ReplaceCredentialSourceAccessCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceCredentialSourceAccessCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Removes a credential and what it opens. Returns its id, because there is nothing left to re-read.
    /// </summary>
    [Operation<RemoveCredentialCommand>]
    public static async Task<Guid> RemoveCredentialAsync(
        RemoveCredentialCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RemoveCredentialCommand, Guid>(input, cancellationToken);

    // ── Issuing, one field per purpose (ADR018) ──
    //
    // Mutations for the reason issuing a target session is one: none is a read, each writes an audit row. Each returns
    // a credential's secret, under the internal permission of the use it serves.

    /// <summary>
    /// What fetching a blueprint version's artifact authenticates with, or null when no credential opens it.
    /// </summary>
    [Operation<IssueSourceCredentialCommand>]
    public static async Task<CredentialAccess?> IssueSourceCredentialAsync(
        IssueSourceCredentialCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueSourceCredentialCommand, CredentialAccess?>(input, cancellationToken);

    /// <summary>The directory's credential, narrowed to reading it.</summary>
    [Operation<IssueDirectoryCredentialCommand>]
    public static async Task<TokenAccess?> IssueDirectoryCredentialAsync(
        IssueDirectoryCredentialCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueDirectoryCredentialCommand, TokenAccess?>(input, cancellationToken);

    /// <summary>The Slack app's token or the Teams bot's, for a post.</summary>
    [Operation<IssueChatCredentialCommand>]
    public static async Task<CredentialAccess?> IssueChatCredentialAsync(
        IssueChatCredentialCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueChatCredentialCommand, CredentialAccess?>(input, cancellationToken);

    /// <summary>The mail relay, for a message.</summary>
    [Operation<IssueMailRelayCommand>]
    public static async Task<MailRelayAccess?> IssueMailRelayAsync(
        IssueMailRelayCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueMailRelayCommand, MailRelayAccess?>(input, cancellationToken);

    /// <summary>A webhook's signing key, and the one before it while it still signs.</summary>
    [Operation<IssueWebhookSigningKeyCommand>]
    public static async Task<SigningKeyAccess?> IssueWebhookSigningKeyAsync(
        IssueWebhookSigningKeyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueWebhookSigningKeyCommand, SigningKeyAccess?>(input, cancellationToken);

    /// <summary>Asks for the credential to be presented again everywhere it is used.</summary>
    [Operation<RequestCredentialCheckCommand>]
    public static async Task<CredentialModel?> RequestCredentialCheckAsync(
        RequestCredentialCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RequestCredentialCheckCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Records whether the credential was accepted where one purpose uses it.</summary>
    [Operation<RecordCredentialVerificationCommand>]
    public static async Task<CredentialModel?> RecordCredentialVerificationAsync(
        RecordCredentialVerificationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordCredentialVerificationCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Records what reading the directory found, on the credential the directory is read with. Null when there is no
    /// such credential.
    /// </summary>
    [Operation<RecordDirectoryReadCommand>]
    public static async Task<Guid?> RecordDirectoryReadAsync(
        RecordDirectoryReadCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordDirectoryReadCommand, Guid?>(input, cancellationToken);

    /// <summary>
    /// The credential and the address to present it at, for each place where one purpose uses it. The address is chosen
    /// under the credential's own prefixes. Only the connection check uses this.
    /// </summary>
    [Operation<IssueCredentialForCheckCommand>]
    public static async Task<IReadOnlyList<CredentialCheckRequest>?> IssueCredentialForCheckAsync(
        IssueCredentialForCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueCredentialForCheckCommand, IReadOnlyList<CredentialCheckRequest>?>(input, cancellationToken);

    /// <summary>
    /// What the credential's own check presents to its issuer, or the answer when the Orchestrator already asked the
    /// issuer itself. Only the connection check uses this.
    /// </summary>
    [Operation<IssueCredentialForIdentityCheckCommand>]
    public static async Task<CredentialIdentityProbe?> IssueCredentialForIdentityCheckAsync(
        IssueCredentialForIdentityCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueCredentialForIdentityCheckCommand, CredentialIdentityProbe?>(input, cancellationToken);

    /// <summary>Records what asking the credential's issuer found.</summary>
    [Operation<RecordCredentialIdentityCheckCommand>]
    public static async Task<CredentialModel?> RecordCredentialIdentityCheckAsync(
        RecordCredentialIdentityCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordCredentialIdentityCheckCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    private static async Task<CredentialModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetCredentialByIdQuery, CredentialModel?>(
            new GetCredentialByIdQuery(id), cancellationToken);
}

/// <summary>
/// A credential as input. It is <c>@oneOf</c>, with a member per type the Portal registers (see ADR009).
/// </summary>
public sealed class CredentialInputType : InputObjectType<CredentialInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<CredentialInput> descriptor) => descriptor.OneOf();
}
