namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A GitLab access token, presented to its instance's API.</summary>
public sealed class GitLabTokenCredential : Credential
{
    private GitLabTokenIdentity _identity = null!;

    // EF Core
    private GitLabTokenCredential() { }

    internal GitLabTokenCredential(Basics basics, GitLabTokenIdentity identity) : base(basics, identity) => _identity = identity;

    public override GitLabTokenIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (GitLabTokenIdentity)identity;
}
