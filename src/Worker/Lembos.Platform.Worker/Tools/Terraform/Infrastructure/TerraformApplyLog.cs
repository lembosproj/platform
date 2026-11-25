using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// What <c>terraform apply -json</c> printed, read line by line. It keeps the message each event carries, which the
/// step's log shows, and what happened to each resource, which the step's report shows (ADR012).
/// </summary>
/// <remarks>
/// <b>Read from the tool's own events</b>, the machine-readable UI that Terraform documents, rather than from its
/// human-readable lines, whose wording changes between versions. Each event carries the line a person would have read,
/// so the log reads as it did, without the colours. Lines from both streams arrive here on the reader threads, so a
/// lock guards what this class keeps.
/// </remarks>
internal sealed partial class TerraformApplyLog
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Progress> _resources = new(StringComparer.Ordinal);

    /// <summary>Reads one line the tool printed, and gives what a reader is shown for it.</summary>
    public string Read(string line)
    {
        if (Parse(line) is not { } parsed)
            return line;

        using (parsed)
        {
            var root = parsed.RootElement;

            if (Text(root, "type") is { } type && type.StartsWith("apply_", StringComparison.Ordinal)
                && root.TryGetProperty("hook", out var hook) && AddressOf(hook) is { } address)
            {
                lock (_gate)
                    Record(address, type, hook);
            }
            else if (ErrorOf(root) is ({ } erred, { } error))
            {
                lock (_gate)
                    ProgressOf(erred).Errors.Add(error);
            }

            return Shown(root) ?? line;
        }
    }

    /// <summary>
    /// What a reader is shown for <paramref name="output"/>, the tool's whole standard output: each event's message,
    /// and each line that is not an event, unchanged.
    /// </summary>
    public static string Readable(string output)
    {
        var shown = new StringBuilder();

        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');

            if (Parse(trimmed) is { } parsed)
            {
                using (parsed)
                    shown.AppendLine(Shown(parsed.RootElement) ?? trimmed);
            }
            else if (trimmed.Length > 0)
            {
                shown.AppendLine(trimmed);
            }
        }

        return shown.ToString();
    }

    /// <summary>
    /// What happened to each resource that the plan named. A plan that was applied whole did every change it held. For
    /// one that stopped, the changes the tool said it finished are done, the ones it said failed are failed, the ones
    /// it started and never ended are unfinished, and the rest were not reached.
    /// </summary>
    /// <param name="planned">
    /// The changes of the plan that was applied, as its report lists them, or null when it named none.
    /// </param>
    /// <param name="succeeded">Whether the apply went through.</param>
    public IReadOnlyList<AppliedChange>? Changes(IReadOnlyList<PlannedChange>? planned, bool succeeded)
    {
        if (planned is null)
            return null;

        lock (_gate)
        {
            return
            [
                .. planned.Select(change =>
                {
                    _resources.TryGetValue(change.Address, out var progress);

                    return new AppliedChange(
                        change.Address, change.Action, succeeded ? ChangeOutcome.Done : OutcomeOf(progress), progress?.Seconds,
                        Error: ErrorsOf(progress), ExistingId: succeeded ? null : ExistingIdOf(progress));
                })
            ];
        }
    }

    /// <summary>
    /// Every error the tool tied to a resource, each in its own paragraph, cut to the length a report holds.
    /// </summary>
    private static string? ErrorsOf(Progress? progress)
    {
        if (progress is not { Errors.Count: > 0 })
            return null;

        var said = string.Join("\n\n", progress.Errors);

        return said.Length <= PlannedChangeList.MaxError ? said : said[..(PlannedChangeList.MaxError - 1)] + "…";
    }

    /// <summary>
    /// The ID of what already stands at the resource's address, where its error is a provider saying so. azurerm names
    /// it: <c>A resource with the ID "…" already exists - to be managed via Terraform this resource needs to be imported
    /// into the State</c>. Other providers' errors name no ID, so nothing there can be adopted from the run.
    /// </summary>
    private static string? ExistingIdOf(Progress? progress) =>
        progress?.Errors
            .Select(error => AlreadyExists().Match(error))
            .FirstOrDefault(match => match.Success)?.Groups["id"].Value;

    [GeneratedRegex("A resource with the ID \"(?<id>[^\"\\r\\n]+)\" already exists - to be managed via Terraform this resource needs to be imported into the State")]
    private static partial Regex AlreadyExists();

    private static ChangeOutcome OutcomeOf(Progress? progress) => progress switch
    {
        null => ChangeOutcome.NotReached,
        { Failed: true } => ChangeOutcome.Failed,
        { Finished: > 0 } ended when ended.Finished >= ended.Started => ChangeOutcome.Done,
        _ => ChangeOutcome.Unfinished
    };

    /// <remarks>
    /// A replacement is two operations on one address, a destroy and a create. So a resource counts as finished once
    /// every operation it started has finished, and its time is the two times added together.
    /// </remarks>
    private void Record(string address, string type, JsonElement hook)
    {
        var progress = ProgressOf(address);

        switch (type)
        {
            case "apply_start":
                progress.Started++;
                break;
            case "apply_complete":
                progress.Finished++;
                progress.Seconds = (progress.Seconds ?? 0) + ElapsedOf(hook);
                break;
            case "apply_errored":
                progress.Failed = true;
                progress.Seconds = (progress.Seconds ?? 0) + ElapsedOf(hook);
                break;
        }
    }

    /// <summary>
    /// The line a person reads for an event: its message and, for a diagnostic, its detail under it. The detail is
    /// where Terraform says what went wrong and, for a held lock, who holds it.
    /// </summary>
    private static string? Shown(JsonElement root)
    {
        if (Text(root, "@message") is not { } message)
            return null;

        return root.TryGetProperty("diagnostic", out var diagnostic) && Text(diagnostic, "detail") is { Length: > 0 } detail
            ? $"{message}\n\n{detail}\n"
            : message;
    }

    private Progress ProgressOf(string address)
    {
        if (!_resources.TryGetValue(address, out var progress))
            _resources[address] = progress = new Progress();

        return progress;
    }

    /// <summary>
    /// The resource an error diagnostic is about, and what it says: its summary, with its detail under it. Terraform
    /// names the resource when the error came from changing one, and that ties the error to the resource's row. An
    /// error about no resource stays with the step.
    /// </summary>
    private static (string? Address, string? Error) ErrorOf(JsonElement root)
    {
        if (!root.TryGetProperty("diagnostic", out var diagnostic) || Text(diagnostic, "severity") != "error"
            || Text(diagnostic, "address") is not { Length: > 0 } address)
            return (null, null);

        var said = Text(diagnostic, "detail") is { Length: > 0 } detail
            ? $"{Text(diagnostic, "summary")}\n\n{detail}"
            : Text(diagnostic, "summary");

        return (address, said);
    }

    private static JsonDocument? Parse(string line)
    {
        if (!line.TrimStart().StartsWith('{'))
            return null;

        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? AddressOf(JsonElement hook) =>
        hook.TryGetProperty("resource", out var resource) ? Text(resource, "addr") : null;

    private static int ElapsedOf(JsonElement hook) =>
        hook.TryGetProperty("elapsed_seconds", out var elapsed) && elapsed.TryGetInt32(out var seconds) ? seconds : 0;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed class Progress
    {
        public int Started { get; set; }

        public int Finished { get; set; }

        public bool Failed { get; set; }

        public int? Seconds { get; set; }

        /// <summary>What went wrong with the resource, when the tool said so: every error it gave, in order.</summary>
        public List<string> Errors { get; } = [];
    }
}
