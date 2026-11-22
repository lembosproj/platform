namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>An Entra app's service principal and its client secret, handed to a tool step as itself.</summary>
public sealed class AzureServicePrincipalCredential : Credential
{
    private AzureServicePrincipalIdentity _identity = null!;

    // EF Core
    private AzureServicePrincipalCredential() { }

    internal AzureServicePrincipalCredential(Basics basics, AzureServicePrincipalIdentity identity) : base(basics, identity) => _identity = identity;

    public override AzureServicePrincipalIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (AzureServicePrincipalIdentity)identity;
}
