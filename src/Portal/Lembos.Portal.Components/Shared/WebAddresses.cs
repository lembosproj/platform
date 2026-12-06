namespace Lembos.Portal.Components.Shared;

/// <summary>Which values are web addresses, so a page draws them as links.</summary>
public static class WebAddresses
{
    /// <summary>
    /// The value when it is an absolute http or https address, as a service's url output or a pipeline's run is; null
    /// otherwise. A bare host is not one: its scheme and port are the environment's to say, not the page's to guess.
    /// </summary>
    public static string? Of(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp)
            ? value
            : null;
}
