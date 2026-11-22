namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A Google service account the Orchestrator impersonates from its own Google identity.</summary>
public sealed class GcpImpersonationCredential : Credential
{
    private GcpImpersonationIdentity _identity = null!;

    // EF Core
    private GcpImpersonationCredential() { }

    internal GcpImpersonationCredential(Basics basics, GcpImpersonationIdentity identity) : base(basics, identity) => _identity = identity;

    public override GcpImpersonationIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (GcpImpersonationIdentity)identity;
}
