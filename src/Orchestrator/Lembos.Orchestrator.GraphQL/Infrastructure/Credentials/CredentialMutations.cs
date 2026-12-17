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
    public static Task<CredentialPayload> RegisterCredentialAsync(
        RegisterCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<RegisterCredentialCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

    [Operation<RenameCredentialCommand>]
    public static Task<CredentialPayload> RenameCredentialAsync(
        RenameCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameCredentialCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

    [Operation<UpdateCredentialDescriptionCommand>]
    public static Task<CredentialPayload> UpdateCredentialDescriptionAsync(
        UpdateCredentialDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateCredentialDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

    /// <summary>Replaces the secret together with who it authenticates as, and checks every use of it again.</summary>
    [Operation<RotateCredentialCommand>]
    public static Task<CredentialPayload> RotateCredentialAsync(
        RotateCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RotateCredentialCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

    [Operation<ChangeCredentialOwnerCommand>]
    public static Task<CredentialPayload> ChangeCredentialOwnerAsync(
        ChangeCredentialOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeCredentialOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

    /// <summary>Sets where the credential opens one type of source. No prefixes stops it opening that type.</summary>
    [Operation<SetCredentialSourceAccessCommand>]
    public static Task<CredentialPayload> SetCredentialSourceAccessAsync(
        SetCredentialSourceAccessCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetCredentialSourceAccessCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

    /// <summary>
    /// Removes a credential and what it opens. Returns its id, because there is nothing left to re-read.
    /// </summary>
    [Operation<RemoveCredentialCommand>]
    public static Task<IdPayload> RemoveCredentialAsync(
        RemoveCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RemoveCredentialCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    // ── Issuing, one field per purpose (ADR018) ──
    //
    // Mutations for the reason issuing a target session is one: none is a read, each writes an audit row. Each returns
    // a credential's secret, under the internal permission of the use it serves.

    /// <summary>
    /// What fetching a blueprint version's artifact authenticates with, or null when no credential opens it.
    /// </summary>
    [Operation<IssueSourceCredentialCommand>]
    public static Task<CredentialAccessPayload> IssueSourceCredentialAsync(
        IssueSourceCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueSourceCredentialCommand, CredentialAccess?>(input, cancellationToken),
            CredentialAccessPayload.Of,
            CredentialAccessPayload.Refused);

    /// <summary>What a documentation read checks its repository out with, or null when no credential opens it.</summary>
    [Operation<IssueDocumentationCredentialCommand>]
    public static Task<CredentialAccessPayload> IssueDocumentationCredentialAsync(
        IssueDocumentationCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueDocumentationCredentialCommand, CredentialAccess?>(input, cancellationToken),
            CredentialAccessPayload.Of,
            CredentialAccessPayload.Refused);

    /// <summary>The directory's credential, narrowed to reading it.</summary>
    [Operation<IssueDirectoryCredentialCommand>]
    public static Task<TokenAccessPayload> IssueDirectoryCredentialAsync(
        IssueDirectoryCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueDirectoryCredentialCommand, TokenAccess?>(input, cancellationToken),
            TokenAccessPayload.Of,
            TokenAccessPayload.Refused);

    /// <summary>The Slack app's token or the Teams bot's, for a post.</summary>
    [Operation<IssueChatCredentialCommand>]
    public static Task<CredentialAccessPayload> IssueChatCredentialAsync(
        IssueChatCredentialCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueChatCredentialCommand, CredentialAccess?>(input, cancellationToken),
            CredentialAccessPayload.Of,
            CredentialAccessPayload.Refused);

    /// <summary>The mail relay, for a message.</summary>
    [Operation<IssueMailRelayCommand>]
    public static Task<MailRelayAccessPayload> IssueMailRelayAsync(
        IssueMailRelayCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueMailRelayCommand, MailRelayAccess?>(input, cancellationToken),
            MailRelayAccessPayload.Of,
            MailRelayAccessPayload.Refused);

    /// <summary>A webhook's signing key, and the one before it while it still signs.</summary>
    [Operation<IssueWebhookSigningKeyCommand>]
    public static Task<SigningKeyAccessPayload> IssueWebhookSigningKeyAsync(
        IssueWebhookSigningKeyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueWebhookSigningKeyCommand, SigningKeyAccess?>(input, cancellationToken),
            SigningKeyAccessPayload.Of,
            SigningKeyAccessPayload.Refused);

    /// <summary>Asks for the credential to be presented again everywhere it is used.</summary>
    [Operation<RequestCredentialCheckCommand>]
    public static Task<CredentialPayload> RequestCredentialCheckAsync(
        RequestCredentialCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RequestCredentialCheckCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

    /// <summary>Records whether the credential was accepted where one purpose uses it.</summary>
    [Operation<RecordCredentialVerificationCommand>]
    public static Task<CredentialPayload> RecordCredentialVerificationAsync(
        RecordCredentialVerificationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordCredentialVerificationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

    /// <summary>
    /// Records what reading the directory found, on the credential the directory is read with. Null when there is no
    /// such credential.
    /// </summary>
    [Operation<RecordDirectoryReadCommand>]
    public static Task<IdPayload> RecordDirectoryReadAsync(
        RecordDirectoryReadCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordDirectoryReadCommand, Guid?>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    /// <summary>
    /// The credential and the address to present it at, for each place where one purpose uses it. The address is chosen
    /// under the credential's own prefixes. Only the connection check uses this.
    /// </summary>
    [Operation<IssueCredentialForCheckCommand>]
    public static Task<CredentialCheckRequestsPayload> IssueCredentialForCheckAsync(
        IssueCredentialForCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueCredentialForCheckCommand, IReadOnlyList<CredentialCheckRequest>?>(input, cancellationToken),
            CredentialCheckRequestsPayload.Of,
            CredentialCheckRequestsPayload.Refused);

    /// <summary>
    /// What the credential's own check presents to its issuer, or the answer when the Orchestrator already asked the
    /// issuer itself. Only the connection check uses this.
    /// </summary>
    [Operation<IssueCredentialForIdentityCheckCommand>]
    public static Task<CredentialIdentityProbePayload> IssueCredentialForIdentityCheckAsync(
        IssueCredentialForIdentityCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueCredentialForIdentityCheckCommand, CredentialIdentityProbe?>(input, cancellationToken),
            CredentialIdentityProbePayload.Of,
            CredentialIdentityProbePayload.Refused);

    /// <summary>Records what asking the credential's issuer found.</summary>
    [Operation<RecordCredentialIdentityCheckCommand>]
    public static Task<CredentialPayload> RecordCredentialIdentityCheckAsync(
        RecordCredentialIdentityCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordCredentialIdentityCheckCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, CredentialPayload.Of, CredentialPayload.Refused);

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

public sealed record CredentialPayload(CredentialModel? Credential, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static CredentialPayload Of(CredentialModel? credential) => new(credential, []);

    internal static CredentialPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record CredentialAccessPayload(CredentialAccess? CredentialAccess, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static CredentialAccessPayload Of(CredentialAccess? credentialAccess) => new(credentialAccess, []);

    internal static CredentialAccessPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record TokenAccessPayload(TokenAccess? TokenAccess, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static TokenAccessPayload Of(TokenAccess? tokenAccess) => new(tokenAccess, []);

    internal static TokenAccessPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record MailRelayAccessPayload(MailRelayAccess? MailRelayAccess, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static MailRelayAccessPayload Of(MailRelayAccess? mailRelayAccess) => new(mailRelayAccess, []);

    internal static MailRelayAccessPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record SigningKeyAccessPayload(SigningKeyAccess? SigningKeyAccess, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static SigningKeyAccessPayload Of(SigningKeyAccess? signingKeyAccess) => new(signingKeyAccess, []);

    internal static SigningKeyAccessPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record CredentialCheckRequestsPayload(IReadOnlyList<CredentialCheckRequest>? CredentialCheckRequests, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static CredentialCheckRequestsPayload Of(IReadOnlyList<CredentialCheckRequest>? credentialCheckRequests) => new(credentialCheckRequests, []);

    internal static CredentialCheckRequestsPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record CredentialIdentityProbePayload(CredentialIdentityProbe? CredentialIdentityProbe, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static CredentialIdentityProbePayload Of(CredentialIdentityProbe? credentialIdentityProbe) => new(credentialIdentityProbe, []);

    internal static CredentialIdentityProbePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
