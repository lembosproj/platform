using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>Mints the bearer token an EKS cluster accepts, from the AWS credentials a step was issued.</summary>
/// <remarks>
/// The token is a <c>GetCallerIdentity</c> request that is signed but never sent. The cluster sends it and trusts the
/// identity STS answers with, so a generated EKS target stores no credential (ADR011). It is signed here because the
/// .NET SDK cannot presign <c>GetCallerIdentity</c>.
/// </remarks>
internal static class EksToken
{
    /// <summary>
    /// Names the cluster the token is for. It is a signed header, so a token for one cluster cannot be replayed against
    /// another.
    /// </summary>
    private const string ClusterHeader = "x-k8s-aws-id";

    /// <summary>The prefix the Kubernetes side strips before it replays the URL.</summary>
    private const string Prefix = "k8s-aws-v1.";

    /// <summary>
    /// The same as the CLI. The token is presented once, at once, and helm asks for a new one on the next tool step,
    /// so a longer window would only allow a longer replay.
    /// </summary>
    private const int ExpirySeconds = 60;

    /// <param name="region">
    /// The STS endpoint the cluster will call. It is part of the signature, so it must be the cluster's region, not the
    /// region this process runs in.
    /// </param>
    public static string For(
        string clusterName,
        string region,
        string accessKeyId,
        string secretAccessKey,
        string? sessionToken,
        DateTimeOffset now)
    {
        var host = $"sts.{region}.amazonaws.com";
        var slot = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var date = slot[..8];
        var scope = $"{date}/{region}/sts/aws4_request";

        // Ordered, because a canonical query string is sorted by key and the signature is over that
        // ordering — not over the order they are written here.
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["Action"] = "GetCallerIdentity",
            ["Version"] = "2011-06-15",
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = $"{accessKeyId}/{scope}",
            ["X-Amz-Date"] = slot,
            ["X-Amz-Expires"] = ExpirySeconds.ToString(CultureInfo.InvariantCulture),
            ["X-Amz-SignedHeaders"] = $"host;{ClusterHeader}"
        };

        // A session credential carries its token in the query rather than a header, because the cluster
        // replays a URL and has nowhere to put one.
        if (!string.IsNullOrWhiteSpace(sessionToken))
            query["X-Amz-Security-Token"] = sessionToken;

        var canonicalQuery = string.Join('&', query.Select(entry => $"{Encode(entry.Key)}={Encode(entry.Value)}"));

        var canonicalRequest = string.Join('\n',
            "GET",
            "/",
            canonicalQuery,
            $"host:{host}",
            $"{ClusterHeader}:{clusterName}",
            string.Empty,
            $"host;{ClusterHeader}",
            Hex(Sha256(string.Empty)));

        var toSign = string.Join('\n',
            "AWS4-HMAC-SHA256", slot, scope, Hex(Sha256(canonicalRequest)));

        var signature = Hex(HmacSha256(SigningKey(secretAccessKey, date, region), toSign));

        var url = $"https://{host}/?{canonicalQuery}&X-Amz-Signature={signature}";

        return Prefix + Base64Url(url);
    }

    private static byte[] SigningKey(string secret, string date, string region)
    {
        var key = HmacSha256(Encoding.UTF8.GetBytes($"AWS4{secret}"), date);
        key = HmacSha256(key, region);
        key = HmacSha256(key, "sts");

        return HmacSha256(key, "aws4_request");
    }

    /// <summary>URL-safe base64 without padding: the authenticator rejects <c>=</c>.</summary>
    private static string Base64Url(string value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    /// <summary>
    /// RFC 3986 encoding: every character outside the unreserved set is escaped, including the <c>/</c> in the
    /// credential. One left unescaped changes the canonical request that is signed, and the URL still looks correct.
    /// </summary>
    private static string Encode(string value)
    {
        var encoded = new StringBuilder(value.Length * 3);

        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;

            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~')
                encoded.Append(c);
            else
                encoded.Append(CultureInfo.InvariantCulture, $"%{b:X2}");
        }

        return encoded.ToString();
    }

    private static byte[] Sha256(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    private static byte[] HmacSha256(byte[] key, string value) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value));

    private static string Hex(byte[] value) => Convert.ToHexStringLower(value);
}
