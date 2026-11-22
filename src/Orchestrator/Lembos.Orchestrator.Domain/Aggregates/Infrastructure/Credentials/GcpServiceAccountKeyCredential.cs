namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A Google service account and its key, exchanged for access tokens by the Orchestrator alone.</summary>
public sealed class GcpServiceAccountKeyCredential : Credential
{
    private GcpServiceAccountKeyIdentity _identity = null!;

    // EF Core
    private GcpServiceAccountKeyCredential() { }

    internal GcpServiceAccountKeyCredential(Basics basics, GcpServiceAccountKeyIdentity identity) : base(basics, identity) => _identity = identity;

    public override GcpServiceAccountKeyIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (GcpServiceAccountKeyIdentity)identity;
}
