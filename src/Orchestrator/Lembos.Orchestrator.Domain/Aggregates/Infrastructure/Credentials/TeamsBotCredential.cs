namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A Teams bot's Entra app and client secret. The bot posts the platform's notifications in Teams.</summary>
public sealed class TeamsBotCredential : Credential
{
    private TeamsBotIdentity _identity = null!;

    // EF Core
    private TeamsBotCredential() { }

    internal TeamsBotCredential(Basics basics, TeamsBotIdentity identity) : base(basics, identity) => _identity = identity;

    public override TeamsBotIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (TeamsBotIdentity)identity;
}
