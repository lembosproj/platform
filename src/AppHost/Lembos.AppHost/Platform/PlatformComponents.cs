namespace Lembos.AppHost.Platform;

/// <summary>The components the platform contract can address, by their app-host resource names.</summary>
/// <remarks>
/// One list, because three places must spell these names the same way: the distribution decides who receives a
/// setting, the gateway decides who gets a hostname, and the app host decides what to declare. A name spelled
/// differently in one of them fails silently: nothing matches, and nothing is sent.
/// </remarks>
internal static class PlatformComponents
{
    internal const string Identity = "identity";
    internal const string Orchestrator = "orchestrator";
    internal const string Portal = "portal";
    internal const string Worker = "worker";
    internal const string Mcp = "mcp";

    internal static readonly string[] Names = [Identity, Orchestrator, Portal, Worker, Mcp];

    // ── Published names that are not services ──
    //
    // A hostname can front something the contract sends no settings to. These do: most are development
    // infrastructure with a web interface, and one is a second listener on a service that already has a
    // hostname of its own.
    //
    // Kept apart from Names rather than folded into it, because the two lists answer different questions and
    // only one of them is about receiving configuration. Adding "mail" to Names would have the distribution
    // try to send it the user-management mode and fail on a component nothing declares.

    /// <summary>The development mail catcher's web interface.</summary>
    internal const string Mail = "mail";

    /// <summary>The development webhook catcher: where the sample's webhook posts, and its web interface.</summary>
    internal const string Webhooks = "webhooks";

    internal const string FlociUi = "floci";

    internal const string TemporalUi = "temporal";

    internal static readonly string[] Publishable = [.. Names, Mail, Webhooks, FlociUi, TemporalUi];
}
