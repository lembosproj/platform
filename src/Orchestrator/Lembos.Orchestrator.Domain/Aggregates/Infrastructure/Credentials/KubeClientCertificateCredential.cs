namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A client certificate and the cluster that issued it. Its secret is the certificate's private key.</summary>
public sealed class KubeClientCertificateCredential : Credential
{
    private KubeClientCertificateIdentity _identity = null!;

    // EF Core
    private KubeClientCertificateCredential() { }

    internal KubeClientCertificateCredential(Basics basics, KubeClientCertificateIdentity identity) : base(basics, identity) => _identity = identity;

    public override KubeClientCertificateIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (KubeClientCertificateIdentity)identity;
}
