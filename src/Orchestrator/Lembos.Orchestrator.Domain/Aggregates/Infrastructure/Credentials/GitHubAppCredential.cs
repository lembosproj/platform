namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A GitHub App, whose key never leaves the Orchestrator. Each use gets an installation token.</summary>
public sealed class GitHubAppCredential : Credential
{
    private GitHubAppIdentity _identity = null!;

    // EF Core
    private GitHubAppCredential() { }

    internal GitHubAppCredential(Basics basics, GitHubAppIdentity identity) : base(basics, identity) => _identity = identity;

    public override GitHubAppIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (GitHubAppIdentity)identity;
}
