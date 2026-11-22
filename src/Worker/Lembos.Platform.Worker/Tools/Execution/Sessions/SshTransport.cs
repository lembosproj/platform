using System.Text;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using LibGit2Sharp;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Lembos.Platform.Worker.Tools.Execution.Sessions;

/// <summary>
/// The SSH transport that libgit2 is built without, supplied by SSH.NET. With it, a module or chart addressed as
/// <c>git@github.com:acme/infra</c> is fetched with a key, from an image that has no ssh binary.
/// </summary>
/// <remarks>
/// libgit2 still speaks git: it negotiates, reads the pack, and writes the objects. This transport only carries its
/// bytes: one SSH session, and one exec channel that runs <c>git-upload-pack</c>, the same command that <c>git</c>
/// runs over ssh.
/// <para>
/// <b>The key travels beside the call, not through it.</b> libgit2 creates the transport itself and gives no way to
/// hand it a key, and the registration is global to the process. So the key for one fetch is set in an
/// <see cref="AsyncLocal{T}"/> around that fetch. It reaches only the thread that the fetch runs on, so two fetches
/// with two keys cannot see each other's keys.
/// </para>
/// </remarks>
internal static class SshTransport
{
    private static readonly AsyncLocal<(SshArtifactCredential? Key, Action? Presented)> Current = new();

    // Registered once, on first use, for the life of the process: libgit2 keeps one transport table.
    private static readonly Lazy<SmartSubtransportRegistration<SshSmartSubtransport>> Registration =
        new(() => GlobalSettings.RegisterSmartSubtransport<SshSmartSubtransport>("ssh"));

    /// <summary>
    /// Runs <paramref name="work"/> with <paramref name="credential"/> as the key that any ssh:// remote uses.
    /// </summary>
    /// <param name="presented">Called when the key is offered to a server.</param>
    public static T Using<T>(SshArtifactCredential? credential, Action? presented, Func<T> work)
    {
        _ = Registration.Value;

        var previous = Current.Value;
        Current.Value = (credential, presented);

        try
        {
            return work();
        }
        finally
        {
            Current.Value = previous;
        }
    }

    internal static SshArtifactCredential? Key => Current.Value.Key;

    internal static void MarkPresented() => Current.Value.Presented?.Invoke();

    /// <summary>
    /// Opens a session with the key, after it verifies the host key against the one that the credential pins.
    /// </summary>
    /// <remarks>
    /// A credential that pins nothing is refused before anything is sent. The key proves the platform to the host,
    /// but proves nothing about the host to the platform. Without the fingerprint, any server that answers for the
    /// address would be trusted, and what it serves is a module or chart that the execution agent applies. The
    /// aggregate refuses to register such a credential. This is the same rule, at the one place where a fetch could
    /// still go ahead without it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// With a message that says what failed: no pinned fingerprint, an unreadable key, a refused key, a host key
    /// mismatch, or no connection.
    /// </exception>
    internal static SshClient Connect(SshArtifactCredential credential, string host, int port, string? user)
    {
        if (credential.HostKeyFingerprint is not { Length: > 0 } pinned)
        {
            throw new InvalidOperationException(
                $"The SSH credential for {host} pins no host key fingerprint, so nothing could tell {host} from an "
                + $"impostor. Register the fingerprint on the credential; `ssh-keyscan {host} | ssh-keygen -lf -` "
                + "prints it.");
        }

        PrivateKeyFile key;

        try
        {
            key = credential.Passphrase is { Length: > 0 } passphrase
                ? new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(credential.PrivateKey)), passphrase)
                : new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(credential.PrivateKey)));
        }
        catch (Exception error) when (error is SshException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"The SSH private key could not be read — wrong format, or a wrong passphrase: {error.Message}");
        }

        var client = new SshClient(new PrivateKeyConnectionInfo(host, port, user ?? credential.Username, key));
        string? presented = null;

        client.HostKeyReceived += (_, args) =>
        {
            presented = $"SHA256:{args.FingerPrintSHA256}";
            args.CanTrust = string.Equals(presented, pinned.TrimEnd('='), StringComparison.Ordinal);
        };

        try
        {
            client.Connect();
            return client;
        }
        catch (SshAuthenticationException error)
        {
            client.Dispose();
            throw new InvalidOperationException(
                $"SSH authentication failed for {user ?? credential.Username}@{host}: the server refused the key. {error.Message}");
        }
        catch (SshConnectionException error) when (presented is not null)
        {
            client.Dispose();
            throw new InvalidOperationException(
                $"SSH host key mismatch for {host}: it presented {presented}, and the credential pins "
                + $"{pinned}. {error.Message}");
        }
        catch (Exception error) when (error is SshException or System.Net.Sockets.SocketException or TimeoutException)
        {
            client.Dispose();
            throw new InvalidOperationException($"Could not connect to {host}:{port} over SSH: {error.Message}");
        }
    }
}

/// <summary>
/// One libgit2 connection over SSH: a session, and the <c>git-upload-pack</c> channel the fetch talks to.
/// </summary>
/// <remarks>
/// A stateful transport, as libgit2's own ssh transport is. The reference listing and the pack negotiation that
/// follows it are one conversation on one channel. So the second action is handed the stream that the first opened.
/// </remarks>
internal sealed class SshSmartSubtransport : SmartSubtransport
{
    private SshClient? _client;
    private SshCommand? _command;
    private IAsyncResult? _execution;
    private SshUploadPackStream? _stream;

    protected override SmartSubtransportStream Action(string url, GitSmartSubtransportAction action)
    {
        if (action is GitSmartSubtransportAction.ReceivePackList or GitSmartSubtransportAction.ReceivePack)
            throw new NotSupportedException("The platform only fetches over SSH; it never pushes.");

        if (action == GitSmartSubtransportAction.UploadPack && _stream is not null)
            return _stream;

        var credential = SshTransport.Key
            ?? throw new InvalidOperationException(
                $"SSH authentication required for {url}, and no credential's prefix covers it. Give an SSH key "
                + "credential a prefix that does.");

        var uri = new Uri(url);
        var user = string.IsNullOrEmpty(uri.UserInfo) ? null : uri.UserInfo.Split(':')[0];
        var path = Uri.UnescapeDataString(uri.AbsolutePath);

        SshTransport.MarkPresented();
        _client = SshTransport.Connect(credential, uri.Host, uri.Port > 0 ? uri.Port : 22, user);
        _command = _client.CreateCommand($"git-upload-pack '{path.Replace("'", "'\\''")}'");
        _execution = _command.BeginExecute();
        _stream = new SshUploadPackStream(this, _command.CreateInputStream(), _command.OutputStream);

        return _stream;
    }

    protected override void Close()
    {
        _stream?.Release();
        _stream = null;

        if (_command is not null && _execution is not null)
        {
            try
            {
                _command.EndExecute(_execution);
            }
            catch (SshException)
            {
                // The server closes the channel when the fetch has what it needs; nothing here is still owed.
            }
        }

        _command?.Dispose();
        _command = null;
        _execution = null;
        _client?.Dispose();
        _client = null;
    }

    protected override void Dispose()
    {
        Close();
        base.Dispose();
    }
}

/// <summary>
/// libgit2's view of the channel. What it writes goes to the command's input, and what it reads is the command's
/// output.
/// </summary>
internal sealed class SshUploadPackStream(SmartSubtransport transport, Stream input, Stream output)
    : SmartSubtransportStream(transport)
{
    public override int Read(Stream dataStream, long length, out long bytesRead)
    {
        var buffer = new byte[Math.Min(length, 64 * 1024)];
        var read = output.Read(buffer, 0, buffer.Length);

        dataStream.Write(buffer, 0, read);
        bytesRead = read;
        return 0;
    }

    public override int Write(Stream dataStream, long length)
    {
        var buffer = new byte[64 * 1024];
        var remaining = length;

        while (remaining > 0)
        {
            var read = dataStream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0)
                break;

            input.Write(buffer, 0, read);
            remaining -= read;
        }

        input.Flush();
        return 0;
    }

    /// <summary>Tells the server there is nothing more to send, which is what ends git-upload-pack.</summary>
    internal void Release() => input.Dispose();

    protected override void Free()
    {
        Release();
        base.Free();
    }
}
