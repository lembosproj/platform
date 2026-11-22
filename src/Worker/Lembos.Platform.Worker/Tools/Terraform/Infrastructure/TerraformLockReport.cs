using System.Text.RegularExpressions;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// A state lock another step is holding, as terraform reports it when it cannot take the lock itself.
/// </summary>
/// <remarks>
/// <b>Terraform's Recover is a report, not a repair</b> (ADR012). An interrupted terraform leaves state for the work
/// that finished. The next plan reads that state and proposes only the rest. Only a terraform that was killed, rather
/// than interrupted, also leaves a lock. A lock is released with <c>terraform force-unlock</c>. Doing that while the
/// step that holds the lock is still going is how two applies come to write one state. The platform cannot know that
/// the holder is gone. So it says who holds the lock and how to release it, and leaves the action to a person.
/// </remarks>
public sealed partial record TerraformLockReport(string Id, string? Who, string? Operation, string? Created)
{
    /// <summary>The sentence a failed step leads with, ahead of the transcript it came from.</summary>
    public string Describe() =>
        $"The state is locked by other work (lock {Id}"
        + (Who is null ? string.Empty : $", held by {Who}")
        + (Operation is null ? string.Empty : $" for {Operation}")
        + (Created is null ? string.Empty : $", since {Created}")
        + "). If that work is still going, wait for it. If it is gone — cancelled and killed, or its worker "
        + $"died — a person releases the lock with `terraform force-unlock {Id}` against this state. The "
        + "platform does not release a lock on its own: doing that while its holder is still applying is how "
        + "two tools come to write one state.";

    /// <summary>The lock a failed command's transcript reports, or null when it reports none.</summary>
    /// <remarks>
    /// Reads the transcript without the colour escapes that terraform leaves in its diagnostics, because the platform
    /// does not pass <c>-no-color</c> to the commands it streams.
    /// </remarks>
    public static TerraformLockReport? From(string transcript)
    {
        if (string.IsNullOrEmpty(transcript))
            return null;

        var plain = Escapes().Replace(transcript, string.Empty);

        if (!plain.Contains("Error acquiring the state lock", StringComparison.Ordinal))
            return null;

        var id = Field(plain, "ID");

        return id is null
            ? null
            : new TerraformLockReport(id, Field(plain, "Who"), Field(plain, "Operation"), Field(plain, "Created"));
    }

    private static string? Field(string text, string name)
    {
        // Each diagnostic line is drawn inside terraform's │ border, which survives the escapes being removed.
        var match = Regex.Match(text, $@"^[\s│]*{name}:\s+(?<value>.+?)\s*$", RegexOptions.Multiline);
        return match.Success && match.Groups["value"].Value.Length > 0 ? match.Groups["value"].Value : null;
    }

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex Escapes();
}
