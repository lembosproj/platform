namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A Kubernetes service account's bearer token, and the cluster that issued it.</summary>
public sealed class KubeTokenCredential : Credential
{
    private KubeTokenIdentity _identity = null!;

    // EF Core
    private KubeTokenCredential() { }

    internal KubeTokenCredential(Basics basics, KubeTokenIdentity identity) : base(basics, identity) => _identity = identity;

    public override KubeTokenIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (KubeTokenIdentity)identity;
}
