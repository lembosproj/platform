namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>The Google identity the worker runs as.</summary>
public sealed class GcpAmbientCredential : Credential
{
    private GcpAmbientIdentity _identity = null!;

    // EF Core
    private GcpAmbientCredential() { }

    internal GcpAmbientCredential(Basics basics, GcpAmbientIdentity identity) : base(basics, identity) => _identity = identity;

    public override GcpAmbientIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (GcpAmbientIdentity)identity;
}
