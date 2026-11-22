using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>What one tool command did: its exit code and both of its streams.</summary>
internal sealed record ToolProcessResult(int ExitCode, string Output, string Error);

/// <summary>
/// A tool that was stopped because its step was cancelled, with what it had printed by then.
/// </summary>
/// <remarks>
/// It is an <see cref="OperationCanceledException"/>, so everything that already treats a cancelled token as the way
/// out still does. It adds the two facts that the record needs. One is the transcript, which a plain cancellation
/// throws away with the process. The other is whether the tool stopped when it was asked or had to be killed. That is
/// the difference between a step that was cancelled and one that failed, with something possibly left locked.
/// </remarks>
internal sealed class ToolInterruptedException(string transcript, bool killed, CancellationToken token)
    : OperationCanceledException(
        killed
            ? "The tool did not stop within its grace period and was killed."
            : "The tool was interrupted and stopped.",
        token)
{
    /// <summary>Both streams up to the interruption, in the order a reader wants them.</summary>
    public string Transcript { get; } = transcript;

    /// <summary>Whether the tool ignored the interrupt for its whole grace period and was killed instead.</summary>
    public bool Killed { get; } = killed;
}

/// <summary>
/// Runs a tool's binary, and stops it gracefully when the step is cancelled.
/// </summary>
/// <remarks>
/// <b>Shared by every tool because stopping one well is the same problem for all of them</b> (ADR012). A wrapper that
/// only stops waiting leaves the tool running with nobody reading it. For helm, that holds a release in
/// <c>pending-upgrade</c>, which refuses every later rollout.
/// <para>
/// <b>Interrupt first, kill second.</b> A cancel sends SIGINT, which is the signal both tools handle. Terraform
/// finishes the operations it has in flight, writes its state and releases its lock. Helm stops waiting. Only a tool
/// that ignores the signal for the whole grace period is killed, with everything it started. A Terraform provider is
/// a child process, and killing Terraform alone leaves the provider running under init, holding a few hundred
/// megabytes. Killing outright is what leaves a lock held by a process that no longer exists.
/// </para>
/// <para>
/// The grace period is waited for asynchronously, and the activity keeps heartbeating through it. A tool that takes
/// minutes to write its state must not have its activity time out while it writes.
/// </para>
/// </remarks>
internal static class ToolProcess
{
    /// <param name="startInfo">The process to run. Standard output and error are redirected here.</param>
    /// <param name="onLine">
    /// Called with each line as it is produced, on the reader's own thread. A callback that throws is logged
    /// and ignored — a line nobody sees is a smaller failure than an apply that stops.
    /// </param>
    /// <param name="gracePeriod">How long an interrupted tool is given to stop before it is killed.</param>
    /// <exception cref="ToolInterruptedException">The token was cancelled while the tool was running.</exception>
    public static async Task<ToolProcessResult> RunAsync(
        ProcessStartInfo startInfo,
        Action<string>? onLine,
        TimeSpan gracePeriod,
        ILogger logger,
        CancellationToken ct)
    {
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.UseShellExecute = false;

        using var process = new Process();
        process.StartInfo = startInfo;

        var output = new StringBuilder();
        var error = new StringBuilder();

        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is null) return;
            lock (output) output.AppendLine(args.Data);
            Emit(args.Data);
        };

        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is null) return;
            lock (error) error.AppendLine(args.Data);
            Emit(args.Data);
        };

        void Emit(string line)
        {
            if (onLine is null) return;

            try
            {
                onLine(line);
            }
            catch (Exception failure)
            {
                logger.LogDebug(failure, "A transcript line could not be forwarded.");
            }
        }

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            var killed = await StopAsync(process, gracePeriod, logger);

            string transcript;

            lock (output)
                lock (error)
                    transcript = Transcript(output.ToString(), error.ToString());

            throw new ToolInterruptedException(transcript, killed, ct);
        }

        // WaitForExitAsync returns when the process has exited, which can be before the last lines have been
        // read off the pipes. The parameterless wait is the one that drains them.
        process.WaitForExit();

        return new ToolProcessResult(process.ExitCode, output.ToString(), error.ToString());
    }

    /// <summary>Both streams, in the order a reader wants them: what it did, then what went wrong.</summary>
    public static string Transcript(string output, string error) =>
        string.IsNullOrWhiteSpace(error) ? output : $"{output}\n{error}".TrimStart();

    /// <summary>
    /// Interrupts the tool and waits for it to stop, killing it only if it will not.
    /// </summary>
    /// <returns>Whether it had to be killed.</returns>
    /// <remarks>
    /// Every failure here is swallowed. The process may have exited between the check and the signal. The caller is
    /// already leaving with a cancellation, which matters more than this failure.
    /// </remarks>
    private static async Task<bool> StopAsync(Process process, TimeSpan gracePeriod, ILogger logger)
    {
        try
        {
            if (process.HasExited)
                return false;

            logger.LogWarning(
                "Cancelled; interrupting {Tool} {Pid} and giving it {Grace} to stop.",
                process.StartInfo.FileName, process.Id, gracePeriod);

            if (Interrupt(process.Id, logger) && await ExitsWithinAsync(process, gracePeriod))
                return false;

            if (process.HasExited)
                return false;

            logger.LogWarning(
                "{Tool} {Pid} did not stop when interrupted; killing it and everything it started.",
                process.StartInfo.FileName, process.Id);

            process.Kill(entireProcessTree: true);
            await ExitsWithinAsync(process, TimeSpan.FromSeconds(30));

            return true;
        }
        catch (Exception failure)
        {
            logger.LogDebug(failure, "A cancelled tool could not be stopped cleanly.");
            return false;
        }
    }

    private static async Task<bool> ExitsWithinAsync(Process process, TimeSpan limit)
    {
        using var timeout = new CancellationTokenSource(limit);

        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return process.HasExited;
        }
    }

    /// <summary>
    /// Sends SIGINT, which .NET cannot do to another process directly.
    /// </summary>
    /// <remarks>
    /// It calls libc's <c>kill</c> rather than starting the <c>/bin/kill</c> binary. The worker's image is distroless —
    /// no shell, no coreutils — so the binary is not there. Every interrupt through it would fail, and every cancelled
    /// tool step would be killed outright and leave terraform's state lock held.
    /// <para>
    /// On Windows it does nothing, and the caller kills the tool as it does anyway. A console control event reaches
    /// the whole process group, this worker included, so there is no equivalent worth copying.
    /// </para>
    /// </remarks>
    private static bool Interrupt(int pid, ILogger logger)
    {
        if (OperatingSystem.IsWindows())
            return false;

        try
        {
            return Posix.Kill(pid, Posix.SigInt) == 0;
        }
        catch (Exception failure)
        {
            logger.LogDebug(failure, "Could not interrupt process {Pid}.", pid);
            return false;
        }
    }

    private static class Posix
    {
        // The same number on Linux and macOS, which are the two platforms this branch runs on.
        internal const int SigInt = 2;

        // "libc" is resolved by the runtime to the platform's C library — libc.so.6 on glibc, libSystem on
        // macOS — so one declaration serves both.
        [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        internal static extern int Kill(int pid, int signal);
    }
}
