namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A kubeconfig, whole, as its secret: it names its cluster itself.</summary>
public sealed class KubeConfigCredential : Credential
{
    // Its identity has no fields, so there is nothing to store and every one is the same.
    private static readonly KubeConfigIdentity Fieldless = new();

    // EF Core
    private KubeConfigCredential() { }

    internal KubeConfigCredential(Basics basics) : base(basics, Fieldless) { }

    public override KubeConfigIdentity Identity => Fieldless;

    private protected override void Reidentify(CredentialIdentity identity) { }
}
