namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>An AWS role, assumed with the Orchestrator's own identity for each session. It holds no secret.</summary>
public sealed class AwsRoleCredential : Credential
{
    private AwsRoleIdentity _identity = null!;

    // EF Core
    private AwsRoleCredential() { }

    internal AwsRoleCredential(Basics basics, AwsRoleIdentity identity) : base(basics, identity) => _identity = identity;

    public override AwsRoleIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (AwsRoleIdentity)identity;
}
