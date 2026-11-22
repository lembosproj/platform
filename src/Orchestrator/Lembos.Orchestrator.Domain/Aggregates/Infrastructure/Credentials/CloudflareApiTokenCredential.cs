namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A Cloudflare API token, handed to a tool step as itself.</summary>
public sealed class CloudflareApiTokenCredential : Credential
{
    private CloudflareApiTokenIdentity _identity = null!;

    // EF Core
    private CloudflareApiTokenCredential() { }

    internal CloudflareApiTokenCredential(Basics basics, CloudflareApiTokenIdentity identity) : base(basics, identity) =>
        _identity = identity;

    public override CloudflareApiTokenIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (CloudflareApiTokenIdentity)identity;
}
