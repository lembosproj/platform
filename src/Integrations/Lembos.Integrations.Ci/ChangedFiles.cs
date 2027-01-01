using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Lembos.Integrations.Ci;

/// <summary>The files a push changed, or why they are not known. The step never fails for not knowing them.</summary>
/// <param name="WhyUnknown">Null when the files are known, and then no <paramref name="Paths"/> means the push changed none.</param>
internal sealed record ChangedFiles(IReadOnlyList<string> Paths, string? WhyUnknown = null)
{
    /// <summary>
    /// The most files that are named to the platform. A push that changed more is a move or a first import, which
    /// touches most folders anyway, and its list would make a request of megabytes.
    /// </summary>
    public const int MaxFiles = 10_000;

    private static readonly TimeSpan CompareTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The files the pipeline named, or else the ones Git finds between the push's two commits.</summary>
    /// <param name="checkout">The folder the repository is checked out in.</param>
    public static async Task<ChangedFiles> OfAsync(
        DocumentationRefresh push,
        string checkout,
        CancellationToken cancellationToken)
    {
        var changed = push.ChangedFiles is { } named
            ? new ChangedFiles(named)
            : await CompareAsync(push.Before, push.After, checkout, cancellationToken);

        return changed.Paths.Count > MaxFiles ? NotKnown($"the push changed more than {MaxFiles} files") : changed;
    }

    private static async Task<ChangedFiles> CompareAsync(
        string? before,
        string? after,
        string checkout,
        CancellationToken cancellationToken)
    {
        if (before is null || after is null)
            return NotKnown("the pipeline does not say which commit was there before the push");

        if (before.All(digit => digit == '0'))
            return NotKnown("nothing was there before this push");

        if (!IsCommit(before) || !IsCommit(after))
            return NotKnown($"'{before}' and '{after}' are not two commits");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CompareTimeout);

        try
        {
            using var git = Process.Start(Compare(before, after, checkout))!;

            try
            {
                var output = git.StandardOutput.ReadToEndAsync(timeout.Token);
                var error = git.StandardError.ReadToEndAsync(timeout.Token);
                await git.WaitForExitAsync(timeout.Token);

                if (git.ExitCode != 0)
                    return NotKnown($"Git could not compare the commits, as in a shallow checkout ({(await error).Trim()})");

                return new ChangedFiles((await output).Split('\0', StringSplitOptions.RemoveEmptyEntries));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                git.Kill(entireProcessTree: true);
                return NotKnown($"Git did not compare the commits within {CompareTimeout.TotalSeconds:0} seconds");
            }
        }
        catch (Win32Exception exception)
        {
            return NotKnown($"Git could not be run ({exception.Message})");
        }
    }

    private static ProcessStartInfo Compare(string before, string after, string checkout)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = checkout,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };

        // safe.directory: a job in a container often runs as another user than the one that checked out, and Git
        // refuses such a checkout. --no-renames: a page moved out of a folder must name the folder it left. -z: a path
        // as it is, where Git otherwise quotes one that is not ASCII.
        foreach (var argument in (string[])
                 ["-c", "safe.directory=*", "diff-tree", "-r", "--name-only", "--no-renames", "-z", before, after])
            start.ArgumentList.Add(argument);

        start.Environment.Remove(PipelineInputs.VariableFor("private-key"));
        return start;
    }

    private static bool IsCommit(string value) => value.Length >= 7 && value.All(char.IsAsciiHexDigit);

    private static ChangedFiles NotKnown(string why) => new([], why);
}
