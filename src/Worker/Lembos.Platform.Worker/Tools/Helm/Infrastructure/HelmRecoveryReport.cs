using System.Text.Json;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>What an interrupted rollout left behind, and what putting it right takes.</summary>
/// <param name="Status">The release's status as helm reports it, for example <c>pending-upgrade</c>.</param>
/// <param name="RollbackTo">
/// The revision to return to; null where there is none, and the release is uninstalled instead.
/// </param>
public sealed record HelmRecoveryReport(string Status, int? RollbackTo)
{
    /// <summary>What a reader is told, before anything is done about it.</summary>
    public string Describe(string release) => RollbackTo is { } revision
        ? $"Release '{release}' is {Status}, left by a rollout that was interrupted. Rolling it back to "
          + $"revision {revision}, the last one that was serving, so it can be upgraded again."
        : $"Release '{release}' is {Status}, left by a first install that was interrupted, and has no earlier "
          + "revision to return to. Uninstalling it, so it can be installed again.";

    /// <summary>
    /// What a reader of a pass that only plans is told: the pending release was seen, and is left for the apply.
    /// </summary>
    /// <remarks>
    /// A plan held for a person changes nothing, and that includes this. Rolling a release back is a change
    /// to what a cluster is running, so it waits for the approval the rest of the change is waiting for.
    /// </remarks>
    public string Defer(string release, bool preview = false) =>
        $"Release '{release}' is {Status}, left by work that was interrupted. "
        + (preview
            ? "A preview changes nothing, so it is left as it is; the next apply puts it right before it upgrades."
            : "Nothing is changed while planning; "
              + (RollbackTo is { } revision
                  ? $"the apply rolls it back to revision {revision} before it upgrades."
                  : "the apply uninstalls it before it installs again."));

    /// <summary>
    /// Whether the release needs putting right, and how (ADR012).
    /// </summary>
    /// <remarks>
    /// <b>Only a <c>pending-*</c> release.</b> That is the state an interrupted install, upgrade or rollback
    /// leaves, and the one helm refuses to upgrade out of — every later rollout of it fails with "another
    /// operation is in progress" until somebody intervenes. A failed release is not included: helm upgrades
    /// over a failed revision, and <c>--rollback-on-failure</c> has already put it back.
    /// <para>
    /// The revision returned to is the newest earlier one that was ever serving — <c>deployed</c> or
    /// <c>superseded</c>. Where there is none, the release never served anything, so there is nothing to keep,
    /// and it is uninstalled.
    /// </para>
    /// <para>
    /// Null for anything it cannot read: a release that does not exist is a first install, and a document
    /// that will not parse is not a reason to take a release away.
    /// </para>
    /// </remarks>
    public static HelmRecoveryReport? From(string statusJson, string historyJson)
    {
        try
        {
            using var status = JsonDocument.Parse(statusJson);

            if (!status.RootElement.TryGetProperty("info", out var info)
                || !info.TryGetProperty("status", out var state)
                || state.GetString() is not { } current
                || !current.StartsWith("pending-", StringComparison.Ordinal))
            {
                return null;
            }

            var version = status.RootElement.TryGetProperty("version", out var number)
                && number.TryGetInt32(out var parsed)
                    ? parsed
                    : int.MaxValue;

            using var history = JsonDocument.Parse(string.IsNullOrWhiteSpace(historyJson) ? "[]" : historyJson);

            int? serving = null;

            if (history.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in history.RootElement.EnumerateArray())
                {
                    if (!entry.TryGetProperty("revision", out var revisionElement)
                        || !revisionElement.TryGetInt32(out var revision)
                        || revision >= version
                        || !entry.TryGetProperty("status", out var entryStatus))
                    {
                        continue;
                    }

                    if (entryStatus.GetString() is "deployed" or "superseded"
                        && (serving is null || revision > serving))
                    {
                        serving = revision;
                    }
                }
            }

            return new HelmRecoveryReport(current, serving);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
