using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// Turning an issued session into something helm can reach a cluster with.
/// </summary>
/// <remarks>
/// The broker issues one of three shapes and helm reads none of them as they are: it wants a file named by
/// <c>KUBECONFIG</c>. What matters here is that every shape the broker can issue produces one, and that
/// a session that is not a cluster's is refused rather than letting helm fall back to whatever kubeconfig the
/// worker's own user has — a rollout reaching a cluster nobody pointed it at is the worst failure
/// available on this path.
/// </remarks>
[TestClass]
public class KubeSessionTests
{
    private string _directory = null!;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"lembos-kube-{Guid.CreateVersion7():N}");
        System.IO.Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (System.IO.Directory.Exists(_directory))
            System.IO.Directory.Delete(_directory, recursive: true);
    }

    private static readonly DateTimeOffset Later = DateTimeOffset.UtcNow.AddHours(1);

    private static KubeTokenSession Token(
        string host = "https://cluster.invalid:6443", string? authority = "YmFzZTY0", bool skips = false,
        string token = "sha256~secret") =>
        new(host, authority, skips, null, token, Later);

    // Why: the shape a real cluster binding usually takes — the broker hands over a whole kubeconfig and
    // it is written through unchanged.
    [TestMethod]
    public void AWholeKubeConfig_IsWrittenThrough()
    {
        var environment = KubeSession.Write(_directory, new KubeconfigSession("apiVersion: v1\nkind: Config\n", Later));

        Assert.Contains("kind: Config", File.ReadAllText(environment["KUBECONFIG"]));
    }

    // Why: the service-account shape, which has to be assembled from the server, its CA and the token.
    [TestMethod]
    public void AServiceAccountToken_BecomesAKubeConfigPointedAtItsServer()
    {
        var environment = KubeSession.Write(_directory, Token());

        var written = File.ReadAllText(environment["KUBECONFIG"]);

        Assert.Contains("server: https://cluster.invalid:6443", written);
        Assert.Contains("token: sha256~secret", written);
        Assert.Contains("certificate-authority-data: YmFzZTY0", written);
    }

    // Why: an emulator presents a certificate nothing has signed, and the broker says so when it issues the
    // session. Only that word turns verification off; the absence of a CA does not.
    [TestMethod]
    public void ATokenTheBrokerMarkedUnverified_SkipsVerificationExplicitly()
    {
        var environment = KubeSession.Write(
            _directory, Token("https://emulator.invalid:6443", authority: null, skips: true));

        Assert.Contains("insecure-skip-tls-verify: true", File.ReadAllText(environment["KUBECONFIG"]));
    }

    // Why: a server with no CA named is verified against the system's roots, as a publicly signed one is — never by
    // skipping verification. Skipped, a cluster registered without its CA would be reached by whatever answered for its
    // address, and a rollout would land wherever that was.
    [TestMethod]
    public void ATokenWithNoCertificateAuthority_IsVerifiedAgainstThePublicRoots()
    {
        var environment = KubeSession.Write(_directory, Token("https://k8s.example.test:6443", authority: null));

        var written = File.ReadAllText(environment["KUBECONFIG"]);

        Assert.DoesNotContain("insecure-skip-tls-verify", written);
        Assert.DoesNotContain("certificate-authority-data", written);
        Assert.Contains("server: https://k8s.example.test:6443", written);
    }

    // Why: the broker issues a client certificate as one of its three shapes; refused here, a cluster reached that way
    // could be checked and never deployed to.
    [TestMethod]
    public void AClientCertificate_BecomesAKubeConfigWithTheCertificateAndItsKey()
    {
        const string certificate = "-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----";
        const string key = "-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----";

        var environment = KubeSession.Write(
            _directory,
            new KubeClientCertificateSession("https://cluster.invalid:6443", "YmFzZTY0", false, null, certificate, key, Later));

        var written = File.ReadAllText(environment["KUBECONFIG"]);

        Assert.Contains("client-certificate-data: " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(certificate)), written);
        Assert.Contains("client-key-data: " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(key)), written);
        Assert.DoesNotContain("token:", written);
    }

    // Why: a CA that arrived is verified against, whatever else the session says.
    [TestMethod]
    public void ACertificateAuthority_IsVerifiedAgainstEvenWhenTheBrokerAlsoMarkedItUnverified()
    {
        var environment = KubeSession.Write(_directory, Token(skips: true));

        var written = File.ReadAllText(environment["KUBECONFIG"]);

        Assert.Contains("certificate-authority-data: YmFzZTY0", written);
        Assert.DoesNotContain("insecure-skip-tls-verify", written);
    }

    // Why: the whole point. Falling back to the worker's own kubeconfig would deploy somebody's chart
    // into whichever cluster this machine happens to be pointed at.
    [TestMethod]
    public void ADestinationOfferingNoWayToReachACluster_IsRefused()
    {
        // A cloud account on its own is not enough: a rollout goes to a cluster target, and an AWS
        // credential says nothing about which cluster it may use.
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(
            () => KubeSession.Write(_directory, new AwsSession(new AwsKeys("AKIA", "secret", null), null, null, false, Later)));

        Assert.Contains("issued no Kubernetes credential", refusal.Message);
        Assert.IsFalse(File.Exists(Path.Combine(_directory, "kubeconfig")), "Nothing should have been written.");
    }

    // Why: a generated EKS target arrives like a registered cluster — the broker exchanged its parent
    // account's session for a cluster token — so the worker writes the same kubeconfig for both, and no
    // longer mints a token from an AWS session and a cluster assembled from output names.
    [TestMethod]
    public void AnExchangedClusterSession_WritesAKubeConfigForThatCluster()
    {
        var environment = KubeSession.Write(_directory, Token("https://localhost:6502", token: "k8s-aws-v1.token"));

        var written = File.ReadAllText(environment["KUBECONFIG"]);

        Assert.Contains("server: https://localhost:6502", written);
        Assert.Contains("certificate-authority-data: YmFzZTY0", written);
        Assert.Contains("token: k8s-aws-v1.token", written);
    }

    // Why: it is a credential on disk. Readable by anything else on the machine is a different exposure
    // from readable by this process.
    [TestMethod]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void TheWrittenKubeConfig_IsReadableOnlyByThisUser()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("Unix file modes do not apply on Windows.");

        var environment = KubeSession.Write(_directory, new KubeconfigSession("apiVersion: v1\n", Later));

        var mode = File.GetUnixFileMode(environment["KUBECONFIG"]);

        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
    }
}
