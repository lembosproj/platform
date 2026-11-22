using System.Globalization;
using System.Text;

namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// The phrases every <see cref="IDomainEvent.Describe"/> is written with, so two hundred events say the same thing
/// the same way.
/// </summary>
/// <remarks>
/// The rules these follow are in docs/code-conventions.md, under "An event says what happened". A sentence is frozen
/// into its audit entry when it is written (ADR003), so a change here changes what new entries say, never old ones.
/// </remarks>
public static class EventWording
{
    /// <summary>How many items a list names before it counts the rest.</summary>
    private const int Listed = 3;

    private static readonly string[] Small = ["no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    /// <summary>Words a closed-set value carries that are names, and keep their spelling.</summary>
    /// <remarks>Longest first, so <c>GitHub</c> is matched before anything shorter at the same place.</remarks>
    private static readonly (string Token, string Spelling)[] ProperNouns =
    [
        ("Kubernetes", "Kubernetes"), ("Terraform", "Terraform"), ("OpenTofu", "OpenTofu"), ("AsyncApi", "AsyncAPI"), ("OpenApi", "OpenAPI"),
        ("GraphQL", "GraphQL"), ("GitHub", "GitHub"), ("Https", "HTTPS"), ("Helm", "Helm"), ("Grpc", "gRPC"),
        ("Http", "HTTP"), ("Sbom", "SBOM"), ("Slsa", "SLSA"), ("Aws", "AWS"), ("Oci", "OCI"), ("Ssh", "SSH"),
        ("Git", "Git")
    ];

    /// <summary>The name without its namespace: <c>default/payments</c> reads as <c>payments</c>.</summary>
    public static string Name(string qualified) => Split(qualified).Name;

    /// <summary>
    /// <c>Renamed from payments to payments-gateway</c>; <c>Moved from namespace team-a to team-b</c> when only the
    /// namespace changed, which is how an entity passes between teams.
    /// </summary>
    public static string Renamed(string oldName, string newName)
    {
        var (oldNamespace, oldBare) = Split(oldName);
        var (newNamespace, newBare) = Split(newName);

        if (oldNamespace == newNamespace)
            return $"Renamed from {oldBare} to {newBare}";

        return oldBare == newBare && oldNamespace is not null && newNamespace is not null
            ? $"Moved from namespace {oldNamespace} to {newNamespace}"
            : $"Renamed from {oldName} to {newName}";
    }

    /// <summary>
    /// A closed-set value as a word in a sentence: <c>InReview</c> reads <c>in review</c>, <c>GitHubApp</c> reads
    /// <c>GitHub app</c>. A value already written in lower case is the vocabulary as it is, and is left alone.
    /// </summary>
    public static string Term(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "none";

        if (!value.Any(char.IsUpper))
            return value;

        var words = new List<string>();
        var at = 0;

        while (at < value.Length)
        {
            if (value[at] is '-' or '_' or ' ')
            {
                at++;
                continue;
            }

            var proper = ProperNouns.FirstOrDefault(noun =>
                string.CompareOrdinal(value, at, noun.Token, 0, noun.Token.Length) == 0);

            if (proper.Token is not null)
            {
                words.Add(proper.Spelling);
                at += proper.Token.Length;
                continue;
            }

            var start = at++;
            while (at < value.Length && !char.IsUpper(value[at]) && value[at] is not ('-' or '_' or ' '))
                at++;

            words.Add(value[start..at].ToLowerInvariant());
        }

        return string.Join(' ', words);
    }

    /// <summary><c>Lifecycle changed from beta to production</c>, saying so where either side is missing.</summary>
    public static string Changed(string what, string? from, string? to) =>
        (string.IsNullOrWhiteSpace(from), string.IsNullOrWhiteSpace(to)) switch
        {
            (true, true) => $"{what} changed",
            (true, false) => $"{what} set to {to}",
            (false, true) => $"{what} cleared; it was {from}",
            _ => $"{what} changed from {from} to {to}"
        };

    /// <summary>
    /// A number of things: words up to nine, as prose writes them, and figures from ten — <c>one approval</c>,
    /// <c>12 entries</c>, <c>no items</c>.
    /// </summary>
    public static string Count(long count, string singular, string? plural = null) =>
        $"{Number(count)} {(count == 1 ? singular : plural ?? singular + "s")}";

    /// <summary>A number alone, written as <see cref="Count"/> writes one.</summary>
    public static string Number(long count) =>
        count is >= 0 and < 10 ? Small[count] : count.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary><c>a, b and c</c>; past three, <c>a, b, c and 4 more</c>; <c>none</c> for nothing.</summary>
    public static string List(IEnumerable<string> items)
    {
        var all = items.Where(item => !string.IsNullOrWhiteSpace(item)).ToList();

        if (all.Count == 0)
            return "none";

        List<string> shown = all.Count > Listed + 1
            ? [.. all.Take(Listed), $"{all.Count - Listed} more"]
            : all;

        return shown.Count == 1 ? shown[0] : $"{string.Join(", ", shown.Take(shown.Count - 1))} and {shown[^1]}";
    }

    /// <summary>
    /// What a replaced set gained and lost — <c>Tags changed: added pci; removed legacy</c> — rather than both sets
    /// whole, which a reader would have to compare themselves.
    /// </summary>
    public static string Delta(
        string what,
        IEnumerable<string> before,
        IEnumerable<string> after,
        StringComparer? comparer = null)
    {
        comparer ??= StringComparer.Ordinal;

        var was = before.ToList();
        var now = after.ToList();
        var added = now.Except(was, comparer).ToList();
        var removed = was.Except(now, comparer).ToList();

        if (added.Count == 0 && removed.Count == 0)
            return $"{what} reordered";

        if (now.Count == 0)
            return $"{what} cleared; there were {Number(was.Count)}";

        var parts = new List<string>(2);
        if (added.Count > 0)
            parts.Add($"added {List(added)}");
        if (removed.Count > 0)
            parts.Add($"removed {List(removed)}");

        return $"{what} changed: {string.Join("; ", parts)}";
    }

    /// <summary>The sentence and, where there is one, the reason it was given — <c>Archived: superseded</c>.</summary>
    /// <remarks>
    /// The reason keeps the words it was given in, without a closing full stop. A person wrote it, and changing its
    /// case could change the names it carries.
    /// </remarks>
    public static string Because(string sentence, string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? sentence : $"{sentence}: {reason.Trim().TrimEnd('.')}";

    /// <summary>A size in bytes as a person reads one: <c>812 bytes</c>, <c>2.4 MB</c>.</summary>
    public static string Size(long bytes)
    {
        string[] units = ["KB", "MB", "GB", "TB"];

        if (bytes < 1024)
            return Count(bytes, "byte");

        var value = (double)bytes;
        var unit = -1;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    /// <summary>A moment as an entry's sentence names one: <c>23 Oct 2026, 14:05 UTC</c>.</summary>
    /// <remarks>
    /// In UTC and spelled out, because the sentence is frozen and read anywhere. The Portal shows the entry's own time
    /// in the reader's time zone, and a time inside the sentence cannot change with it.
    /// </remarks>
    public static string Moment(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture);

    /// <summary>A day as an entry's sentence names one: <c>23 Oct 2025</c>.</summary>
    public static string Day(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>
    /// A version's status change in the version's own words: <c>Version 1.4.0 deprecated: replaced by 2.0</c>.
    /// </summary>
    /// <param name="noun">What a version of this entity is called: <c>Version</c>, <c>Spec version</c>.</param>
    public static string VersionStatusChanged(
        string noun,
        string tag,
        string oldStatus,
        string newStatus,
        string? reason) =>
        newStatus switch
        {
            "Published" when oldStatus is "Draft" => $"{noun} {tag} moved from draft to published",
            "Published" => $"{noun} {tag} reactivated; it was {Term(oldStatus)}",
            "Deprecated" => Because($"{noun} {tag} deprecated", reason),
            "Withdrawn" => Because($"{noun} {tag} withdrawn", reason),
            _ => $"{noun} {tag} changed from {Term(oldStatus)} to {Term(newStatus)}"
        };

    /// <summary>
    /// A sentence that came in from outside — a tool's error, a reason somebody typed — cut to one line that fits a
    /// sentence of the entry's own.
    /// </summary>
    public static string Excerpt(string? text, int length = 200)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var line = new StringBuilder(Math.Min(text.Length, length + 1));
        foreach (var character in text.Trim())
        {
            if (character is '\r' or '\n')
                break;

            line.Append(character);
        }

        var flat = line.ToString().TrimEnd('.', ' ');
        return flat.Length <= length ? flat : flat[..(length - 1)].TrimEnd() + "…";
    }

    private static (string? Namespace, string Name) Split(string value)
    {
        var slash = value.IndexOf('/');
        return slash > 0 && slash < value.Length - 1 ? (value[..slash], value[(slash + 1)..]) : (null, value);
    }
}
