namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A managed identity the worker runs with. No secret.</summary>
public sealed class AzureAmbientCredential : Credential
{
    private AzureAmbientIdentity _identity = null!;

    // EF Core
    private AzureAmbientCredential() { }

    internal AzureAmbientCredential(Basics basics, AzureAmbientIdentity identity) : base(basics, identity) => _identity = identity;

    public override AzureAmbientIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (AzureAmbientIdentity)identity;
}
