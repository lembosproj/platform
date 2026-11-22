namespace Lembos.Platform.Worker.Tools.Execution.Artifacts;

/// <summary>
/// What a private source is fetched with, in its transport's shape. It is never part of a workflow's arguments or
/// results. An activity obtains it and uses it, so it is never written into the workflow history.
/// </summary>
public abstract record ArtifactCredential;

/// <summary>
/// A username and a token, presented over HTTPS. For a GitHub App, the token is an installation token minted for this
/// fetch.
/// </summary>
public sealed record HttpsArtifactCredential(string Username, string Secret) : ArtifactCredential
{
    /// <summary>Deliberately says nothing secret, so an interpolated credential cannot reach a log.</summary>
    public override string ToString() => $"{Username}:[protected]";
}

/// <summary>A private key, presented over SSH.</summary>
/// <param name="HostKeyFingerprint">
/// The <c>SHA256:</c> fingerprint that the server must present. A credential registered before the fingerprint became
/// required carries null. <c>SshTransport</c> refuses to connect with such a credential rather than accept any key.
/// </param>
public sealed record SshArtifactCredential(
    string Username,
    string PrivateKey,
    string? Passphrase,
    string? HostKeyFingerprint) : ArtifactCredential
{
    public override string ToString() => $"{Username} with an SSH key";
}
