using System.Security.Cryptography;
using Lembos.Core.Configuration;
using Lembos.Identity.Client;

namespace Lembos.Mcp.Server.Configuration;

/// <summary>Where people sign in, and the key this server acts for them with.</summary>
public sealed class IdentityConfig : IValidatableConfig
{
    public const string SectionName = "Identity";

    /// <summary>
    /// The Identity Server's public origin: the issuer of every token, and where an AI tool sends a person to sign in.
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>The AI Agent Runner's private key, as a PKCS#8 PEM.</summary>
    public string AgentRunnerPrivateKey { get; set; } = string.Empty;

    public IdentityConfig Resolved(Func<string?, string?> resolve)
    {
        Url = resolve(Url) ?? Url;
        return this;
    }

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Url))
            yield return $"{SectionName}:Url is empty. There is no Identity Server to sign people in.";

        if (string.IsNullOrWhiteSpace(AgentRunnerPrivateKey))
        {
            yield return $"{SectionName}:AgentRunnerPrivateKey is empty. This server acts for people as the AI Agent "
                         + "Runner, and cannot prove that it is.";
            yield break;
        }

        string? problem = null;

        try
        {
            SigningKey.FromPem(AgentRunnerPrivateKey);
        }
        catch (CryptographicException error)
        {
            problem = error.Message;
        }

        if (problem is not null)
            yield return $"{SectionName}:AgentRunnerPrivateKey is not a private key to sign with: {problem}";
    }
}
