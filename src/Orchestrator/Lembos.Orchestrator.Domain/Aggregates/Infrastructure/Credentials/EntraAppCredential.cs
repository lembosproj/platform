namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A Microsoft Entra app, whose secret never leaves the Orchestrator. Each use gets a Graph token.</summary>
public sealed class EntraAppCredential : Credential
{
    private EntraAppIdentity _identity = null!;

    // EF Core
    private EntraAppCredential() { }

    internal EntraAppCredential(Basics basics, EntraAppIdentity identity) : base(basics, identity) => _identity = identity;

    public override EntraAppIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (EntraAppIdentity)identity;
}
