namespace Lembos.Identity.Client;

/// <summary>
/// How a client proves who it is at the token endpoint.
/// </summary>
/// <remarks>
/// There are two ways, and what a client is decides which one it uses (ADR006). A machine signs a fresh assertion
/// with a key whose public half Identity holds, so nothing reusable crosses the network. No service account has a
/// secret. Only the Portal and the Orchestrator use a secret, because they are web clients that sign people in.
/// </remarks>
public abstract class ClientCredential
{
    private protected ClientCredential(string clientId) => ClientId = clientId;

    public string ClientId { get; }

    /// <summary>A <c>private_key_jwt</c> assertion signed with <paramref name="key"/>, new for every request.</summary>
    public static ClientCredential Key(string clientId, SigningKey key) => new KeyCredential(clientId, key);

    /// <summary>A client secret, posted with the form. For the platform's own web clients only.</summary>
    public static ClientCredential Secret(string clientId, string secret) => new SecretCredential(clientId, secret);

    internal abstract void WriteTo(IDictionary<string, string> form, Uri issuer, DateTimeOffset now);

    private sealed class KeyCredential(string clientId, SigningKey key) : ClientCredential(clientId)
    {
        internal override void WriteTo(IDictionary<string, string> form, Uri issuer, DateTimeOffset now)
        {
            form["client_id"] = ClientId;
            form["client_assertion_type"] = ClientAssertion.AssertionType;
            form["client_assertion"] = ClientAssertion.Create(ClientId, issuer, key, now);
        }
    }

    private sealed class SecretCredential(string clientId, string secret) : ClientCredential(clientId)
    {
        internal override void WriteTo(IDictionary<string, string> form, Uri issuer, DateTimeOffset now)
        {
            form["client_id"] = ClientId;
            form["client_secret"] = secret;
        }
    }
}
