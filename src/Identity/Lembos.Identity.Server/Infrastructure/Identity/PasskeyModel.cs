namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>A WebAuthn passkey response: the credential JSON on success, or an error message on failure.</summary>
public class PasskeyModel
{
    public string? CredentialJson { get; set; }
    public string? Error { get; set; }
}

public enum PasskeyOperation
{
    Create = 0,
    Request = 1
}
