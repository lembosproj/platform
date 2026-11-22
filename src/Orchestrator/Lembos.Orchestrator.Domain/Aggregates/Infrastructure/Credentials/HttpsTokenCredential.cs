namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A username and a token or password over HTTPS, which every git host and registry accepts.</summary>
public sealed class HttpsTokenCredential : Credential
{
    private HttpsTokenIdentity _identity = null!;

    // EF Core
    private HttpsTokenCredential() { }

    internal HttpsTokenCredential(Basics basics, HttpsTokenIdentity identity) : base(basics, identity) => _identity = identity;

    public override HttpsTokenIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (HttpsTokenIdentity)identity;
}
