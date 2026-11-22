using Lembos.Orchestrator.Application.Infrastructure.Credentials;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Credentials;

// What a use of a credential is handed, a check asks for, and a credential's own check presents: an interface each, and
// one type per case with only that case's fields, so a reader matches the transport it can use rather than guessing it
// from which fields are set. Each implementation is registered here, as an interface knows nothing of the types a reader
// may meet.

/// <summary>
/// What one use of a credential authenticates with, one type per transport. Read with a fragment per transport.
/// </summary>
[InterfaceType<CredentialAccess>]
public static partial class CredentialAccessNode;

[ObjectType<TokenAccess>]
public static partial class TokenAccessNode;

[ObjectType<SshKeyAccess>]
public static partial class SshKeyAccessNode;

[ObjectType<TeamsBotAccess>]
public static partial class TeamsBotAccessNode;

[ObjectType<MailRelayAccess>]
public static partial class MailRelayAccessNode;

[ObjectType<SigningKeyAccess>]
public static partial class SigningKeyAccessNode;

/// <summary>
/// What checking one use of a credential asks for: a source and what to present, a refusal, or the directory.
/// </summary>
[InterfaceType<CredentialCheckRequest>]
public static partial class CredentialCheckRequestNode;

[ObjectType<IssuedSourceCheck>]
public static partial class IssuedSourceCheckNode;

[ObjectType<RefusedSourceCheck>]
public static partial class RefusedSourceCheckNode;

[ObjectType<DirectoryCheck>]
public static partial class DirectoryCheckNode;

/// <summary>What a credential's own check presents to its issuer, or the answer when it is already known.</summary>
[InterfaceType<CredentialIdentityProbe>]
public static partial class CredentialIdentityProbeNode;

[ObjectType<AccessIdentityProbe>]
public static partial class AccessIdentityProbeNode;

[ObjectType<SessionIdentityProbe>]
public static partial class SessionIdentityProbeNode;

[ObjectType<AnsweredIdentityProbe>]
public static partial class AnsweredIdentityProbeNode;
