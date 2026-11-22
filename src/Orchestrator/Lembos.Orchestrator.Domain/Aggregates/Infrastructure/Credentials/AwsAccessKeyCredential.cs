namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>An AWS access key, handed to a tool step as itself.</summary>
public sealed class AwsAccessKeyCredential : Credential
{
    private AwsAccessKeyIdentity _identity = null!;

    // EF Core
    private AwsAccessKeyCredential() { }

    internal AwsAccessKeyCredential(Basics basics, AwsAccessKeyIdentity identity) : base(basics, identity) => _identity = identity;

    public override AwsAccessKeyIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (AwsAccessKeyIdentity)identity;
}
