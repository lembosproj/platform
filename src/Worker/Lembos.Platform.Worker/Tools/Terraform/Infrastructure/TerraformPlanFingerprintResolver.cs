using System.Security.Cryptography;
using System.Text;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// One digest of every change a Terraform plan holds. An instance step group's apply half plans again and applies only
/// a plan with the approved plan's fingerprint (ADR012).
/// </summary>
/// <remarks>
/// <b>The one definition.</b> The plan half records the fingerprint on the plan step. The apply half sends it to the
/// Orchestrator, which compares the two. If either half worked it out any other way, every apply would be refused.
/// <para>
/// Each change is a line of the resource's address and its actions, such as <c>aws_s3_bucket.logs:delete,create</c>.
/// Only a change that would do something counts: a no-op and a read change nothing, unless the plan imports the
/// resource, which a person agreed to. An import's line ends in <c>,import</c>. The lines are sorted, so the order
/// Terraform lists the resources in does not matter. The actions keep Terraform's order, because a replacement that
/// destroys first differs from one that creates first.
/// </para>
/// </remarks>
internal static class TerraformPlanFingerprintResolver
{
    /// <returns>The SHA-256 of the sorted lines, joined by line feeds, in lowercase hex.</returns>
    public static string Of(IEnumerable<ResourceChange> changes)
    {
        var lines = changes
            .Where(change => change.Importing || change.Actions is not (["no-op"] or ["read"]))
            .Select(change => $"{change.Address}:{string.Join(',', change.Actions)}{(change.Importing ? ",import" : "")}")
            .Order(StringComparer.Ordinal);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }
}
