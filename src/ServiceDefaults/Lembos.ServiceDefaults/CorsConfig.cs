namespace Lembos.ServiceDefaults;

/// <summary>
/// Which origins a browser may call this service from.
/// </summary>
/// <remarks>
/// One shape for both hosts that answer browser traffic. Each host binds it as a section, so it is checked in
/// the same pass as the rest of that host's configuration, and no host reads it straight out of
/// <c>IConfiguration</c>.
/// </remarks>
public sealed class CorsConfig
{
    public const string SectionName = "Cors";

    /// <summary>
    /// A semicolon-separated list of origins, or <c>*</c> for any.
    /// </summary>
    /// <remarks>
    /// Empty means <b>no</b> cross-origin access, which is the safe reading when nobody set a value. A wildcard
    /// must be written out because it is a decision. It is one string that somebody can search for, and nobody
    /// gets it by forgetting to configure something.
    /// </remarks>
    public string AllowedOrigins { get; set; } = string.Empty;
}
