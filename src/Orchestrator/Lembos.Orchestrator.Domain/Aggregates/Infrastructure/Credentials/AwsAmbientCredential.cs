namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>The identity of the process a tool step runs in (an instance profile, IRSA). It holds no secret.</summary>
public sealed class AwsAmbientCredential : Credential
{
    private AwsAmbientIdentity _identity = null!;

    // EF Core
    private AwsAmbientCredential() { }

    internal AwsAmbientCredential(Basics basics, AwsAmbientIdentity identity) : base(basics, identity) => _identity = identity;

    public override AwsAmbientIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (AwsAmbientIdentity)identity;
}
