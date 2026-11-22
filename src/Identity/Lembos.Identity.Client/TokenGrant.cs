namespace Lembos.Identity.Client;

/// <summary>
/// What a token request asks for: the grant type and the parameters it takes.
/// </summary>
public sealed class TokenGrant
{
    /// <summary>
    /// The scope that carries the APIs' audiences. Every API refuses a token issued without it, and that looks
    /// like a broken API rather than a missing scope.
    /// </summary>
    public const string PlatformScope = "platform";

    private TokenGrant(string type, IReadOnlyDictionary<string, string> parameters)
    {
        Type = type;
        Parameters = parameters;
    }

    public string Type { get; }

    public IReadOnlyDictionary<string, string> Parameters { get; }

    /// <summary>A machine acting on its own authority.</summary>
    public static TokenGrant ClientCredentials(params IEnumerable<string> scopes) =>
        new("client_credentials", Scoped(scopes));

    /// <summary>
    /// A machine acting for the person <paramref name="subjectToken"/> was issued to (RFC 8693), with the
    /// intersection of both authorities (ADR006).
    /// </summary>
    /// <remarks>
    /// The only grant that gives a delegation-only account, such as the AI Agent Runner, any authority. On its own,
    /// its <c>client_credentials</c> token carries no authority. Identity refuses the exchange unless the person
    /// consented to this client. Identity reads that consent from the subject token rather than from its store.
    /// </remarks>
    public static TokenGrant Exchange(string subjectToken, params IEnumerable<string> scopes) =>
        new("urn:ietf:params:oauth:grant-type:token-exchange", Scoped(scopes, new Dictionary<string, string>
        {
            ["subject_token"] = subjectToken,
            ["subject_token_type"] = "urn:ietf:params:oauth:token-type:access_token"
        }));

    /// <summary>A signed-in session's next access token.</summary>
    public static TokenGrant Refresh(string refreshToken) =>
        new("refresh_token", new Dictionary<string, string> { ["refresh_token"] = refreshToken });

    /// <summary>A person's token for their password.</summary>
    /// <remarks>
    /// Every real deployment refuses it. Identity accepts it only when <c>Identity:Login:AllowPasswordGrant</c> is
    /// on. Only the integration tests turn it on, because it is the one way to get a person's token without a
    /// browser.
    /// </remarks>
    public static TokenGrant Password(string username, string password, params IEnumerable<string> scopes) =>
        new("password", Scoped(scopes, new Dictionary<string, string> { ["username"] = username, ["password"] = password }));

    /// <summary>A grant of any type, for a parameter or grant the methods above do not name.</summary>
    public static TokenGrant Of(string type, IReadOnlyDictionary<string, string>? parameters = null) =>
        new(type, parameters ?? new Dictionary<string, string>());

    /// <summary>This grant with one more parameter, or one replaced.</summary>
    public TokenGrant With(string name, string value) =>
        new(Type, new Dictionary<string, string>(Parameters) { [name] = value });

    private static Dictionary<string, string> Scoped(IEnumerable<string> scopes, Dictionary<string, string>? parameters = null)
    {
        parameters ??= [];

        if (string.Join(' ', scopes) is { Length: > 0 } scope)
            parameters["scope"] = scope;

        return parameters;
    }
}
