namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A private key, presented over SSH to repositories addressed that way.</summary>
public sealed class SshKeyCredential : Credential
{
    private SshKeyIdentity _identity = null!;

    // EF Core
    private SshKeyCredential() { }

    internal SshKeyCredential(Basics basics, SshKeyIdentity identity) : base(basics, identity) => _identity = identity;

    public override SshKeyIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (SshKeyIdentity)identity;
}
