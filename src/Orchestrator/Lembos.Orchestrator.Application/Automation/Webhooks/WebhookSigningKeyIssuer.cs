using System.Security.Cryptography;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Webhooks;

/// <summary>
/// The signing keys a group's webhooks are signed with: credentials the group owns, made by the commands that add and
/// rotate a webhook, and shown once (ADR020).
/// </summary>
/// <remarks>
/// They are credentials like any other, so every key is protected, issued and audited the same way. They are generated
/// here rather than registered, because each key belongs to one webhook and nothing else. They are named in a
/// namespace of their own, so the credentials page shows what each one is for, beside the credentials that a group
/// registers itself.
/// </remarks>
public static class WebhookSigningKeyIssuer
{
    public const string Namespace = "webhooks";

    /// <summary>A key in Standard Webhooks' form: <c>whsec_</c>, then 32 random bytes in base64.</summary>
    public static string New() => $"whsec_{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}";

    public static Credential Create(
        ICredentialRepository credentials,
        ICredentialProtector protector,
        Group group,
        string webhookName,
        string key,
        Guid actorId) =>
        credentials.Add(For(protector, group, webhookName, key, actorId));

    /// <summary>
    /// The credential holding <paramref name="key"/> for one webhook of <paramref name="group"/>, not yet stored.
    /// </summary>
    public static SigningKeyCredential For(
        ICredentialProtector protector,
        Group group,
        string webhookName,
        string key,
        Guid actorId)
    {
        var name = QualifiedName.In(Namespace, $"signing-key-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}");

        return SigningKeyCredential.Generate(
            name, Protect(protector, key), group.Id, $"Signs what {group.Name}'s webhook {webhookName} is sent.", actorId);
    }

    public static ProtectedSecret Protect(ICredentialProtector protector, string key) =>
        protector.Protect(CredentialMaterial.For(new SigningKeyIdentity(), key, passphrase: null)!);
}
