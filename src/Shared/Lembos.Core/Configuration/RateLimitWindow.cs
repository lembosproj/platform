namespace Lembos.Core.Configuration;

/// <summary>
/// How much a caller may spend in one fixed window: a count of requests, or of cost where the window prices one.
/// </summary>
/// <remarks>
/// One shape for every budget that Identity, the Orchestrator and the Portal keep, so a window reads the same in each
/// service's settings and in the chart's values.
/// </remarks>
public class RateLimitWindow
{
    public int PermitLimit { get; set; } = 20;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>What is wrong with this window, named under <paramref name="path"/>.</summary>
    public IEnumerable<string> Validate(string path)
    {
        if (PermitLimit < 1)
            yield return $"{path}:PermitLimit is {PermitLimit}. It must be at least 1; a window that admits nothing refuses every caller.";

        if (Window <= TimeSpan.Zero)
            yield return $"{path}:Window is {Window}. It must be longer than zero.";
    }
}
