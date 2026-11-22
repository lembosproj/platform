namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A mail relay, reached over SMTP, and its login when it asks for one.</summary>
public sealed class SmtpRelayCredential : Credential
{
    private SmtpRelayIdentity _identity = null!;

    // EF Core
    private SmtpRelayCredential() { }

    internal SmtpRelayCredential(Basics basics, SmtpRelayIdentity identity) : base(basics, identity) => _identity = identity;

    public override SmtpRelayIdentity Identity => _identity;

    private protected override void Reidentify(CredentialIdentity identity) => _identity = (SmtpRelayIdentity)identity;
}
