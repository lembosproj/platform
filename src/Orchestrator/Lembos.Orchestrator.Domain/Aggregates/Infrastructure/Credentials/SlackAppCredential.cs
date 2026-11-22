namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A Slack app's bot token, which posts the platform's notifications in its workspace.</summary>
public sealed class SlackAppCredential : Credential
{
    // Its identity has no fields, so there is nothing to store and every one is the same.
    private static readonly SlackAppIdentity Fieldless = new();

    // EF Core
    private SlackAppCredential() { }

    internal SlackAppCredential(Basics basics) : base(basics, Fieldless) { }

    public override SlackAppIdentity Identity => Fieldless;

    private protected override void Reidentify(CredentialIdentity identity) { }
}
