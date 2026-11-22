namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>An Okta API token, presented to its organisation's API.</summary>
public sealed class OktaTokenCredential : Credential
{
    private OktaTokenIdentity _identity = null!;

    // EF Core
    private OktaTokenCredential() { }

    internal OktaTokenCredential(Basics basics, OktaTokenIdentity identity) : base(basics, identity) => _identity = identity;

    public override OktaTokenIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (OktaTokenIdentity)identity;
}
