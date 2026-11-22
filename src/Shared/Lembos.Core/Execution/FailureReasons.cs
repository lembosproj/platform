using System.Text;
using System.Text.RegularExpressions;

namespace Lembos.Core.Execution;

/// <summary>
/// Why a tool step failed, as a reader is shown it: the tool's own words, without its terminal's colours and frames,
/// from where it says what went wrong.
/// </summary>
/// <remarks>
/// The platform does not pass <c>-no-color</c> to the commands it streams, and a reason travels from the step to its
/// release, so escapes would reach the release page. The transcript keeps everything. Terraform and Helm both start
/// the failure with <c>Error:</c>, and Terraform frames each one in box-drawing rules.
/// </remarks>
public static partial class FailureReasons
{
    /// <summary>What the fail commands accept, and so the most a reason may say.</summary>
    public const int MaxLength = 1000;

    public static string Clean(string? text, int limit = MaxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "The step failed without saying why.";

        var plain = Escapes().Replace(text, string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

        var lines = plain.Split('\n')
            .Select(line => Frame().Replace(line, string.Empty).TrimEnd())
            .Where(line => !IsRule(line))
            .ToList();

        // From where the tool says what went wrong, where it says so; the plan or upgrade output before it is the
        // transcript's to keep.
        var error = lines.FindIndex(line => line.TrimStart().StartsWith("Error:", StringComparison.Ordinal));

        var reason = new StringBuilder();
        var blank = false;

        foreach (var line in error >= 0 ? lines.Skip(error) : lines)
        {
            if (line.Length == 0)
            {
                blank = reason.Length > 0;
                continue;
            }

            if (blank)
                reason.Append('\n');

            if (reason.Length > 0)
                reason.Append('\n');

            reason.Append(line);
            blank = false;
        }

        var cleaned = reason.ToString().Trim();

        if (cleaned.Length == 0)
            return "The step failed without saying why.";

        return cleaned.Length <= limit ? cleaned : Shortened(cleaned, limit);
    }

    // Cut back to a line, so the reason ends on something whole.
    private static string Shortened(string text, int limit)
    {
        var cut = text[..(limit - 1)];
        var newline = cut.LastIndexOf('\n');

        return (newline > limit / 2 ? cut[..newline] : cut).TrimEnd() + "…";
    }

    private static bool IsRule(string line) =>
        line.Length > 0 && line.All(character => character is '╷' or '╵' or '─' or ' ');

    /// <summary>Terminal escapes: colours and cursor moves (CSI), and window titles and links (OSC).</summary>
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)|\x1B[@-Z\\-_]")]
    private static partial Regex Escapes();

    /// <summary>The rule Terraform draws down the left of each diagnostic.</summary>
    [GeneratedRegex(@"^\s*│\s?")]
    private static partial Regex Frame();
}
