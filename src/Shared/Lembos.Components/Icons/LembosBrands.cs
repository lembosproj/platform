namespace Lembos.Components.Icons;

/// <summary>A vendor's or a standard's own mark, drawn where a screen names that vendor or standard.</summary>
/// <param name="Name">What the mark is of, for a reader who cannot see it.</param>
/// <param name="File">The file under <c>wwwroot/brands</c>, without its extension.</param>
/// <param name="HasDarkVariant">
/// Whether <c>{File}-dark.svg</c> exists for the dark theme. It is set for marks that are black or nearly black, which
/// vanish on a dark background. The copy is the vendor's own reversed mark: the dark parts are white and the colours
/// are kept.
/// </param>
public sealed record Brand(string Name, string File, bool HasDarkVariant = false)
{
    public string Source(bool dark) =>
        $"_content/Lembos.Components/brands/{File}{(dark && HasDarkVariant ? "-dark" : "")}.svg";
}

/// <summary>The marks the platform shows, one per vendor or standard it talks to.</summary>
/// <remarks>
/// Files rather than path data like <see cref="LembosIcons"/>. A brand often has a gradient, which is an element with
/// an id. Inlined into every row of a table, the same id would appear many times, and a browser resolves the reference
/// to the first one, even when it is hidden. The files are from Devicons (devicons.io, MIT, the licence is beside
/// them), copied so the Portal draws them without reaching the internet. The AI tools' are from Devicon (devicon.dev). OCI's mark is the project's own, from
/// opencontainers.org. SOAP has no mark, so Lembos draws one: an envelope, a header and an XML body. A wide mark, such
/// as AWS's or the gRPC wordmark, is cropped to its artwork so that it fills the width of its square.
/// <para>
/// A provider without a mark of its own keeps the concept glyph that its screen already draws.
/// </para>
/// </remarks>
public static class LembosBrands
{
    // ── Where things run ──
    public static readonly Brand Aws = new("AWS", "aws", HasDarkVariant: true);
    public static readonly Brand Azure = new("Azure", "azure");
    public static readonly Brand GoogleCloud = new("Google Cloud", "google-cloud");
    public static readonly Brand Kubernetes = new("Kubernetes", "kubernetes");
    public static readonly Brand Cloudflare = new("Cloudflare", "cloudflare");

    // ── How things are provisioned ──
    public static readonly Brand Terraform = new("Terraform", "terraform");
    public static readonly Brand OpenTofu = new("OpenTofu", "opentofu", HasDarkVariant: true);
    public static readonly Brand Helm = new("Helm", "helm", HasDarkVariant: true);

    // ── Where sources come from, and who a credential proves the platform to ──
    public static readonly Brand Git = new("Git", "git");

    /// <summary>Cut down to the square, without its wordmark.</summary>
    public static readonly Brand Oci = new("OCI", "oci", HasDarkVariant: true);

    public static readonly Brand GitHub = new("GitHub", "github", HasDarkVariant: true);
    public static readonly Brand GitLab = new("GitLab", "gitlab");
    public static readonly Brand Microsoft = new("Microsoft", "microsoft");
    public static readonly Brand Okta = new("Okta", "okta", HasDarkVariant: true);

    // ── Who a person signs in with ──
    public static readonly Brand Google = new("Google", "google");
    public static readonly Brand Auth0 = new("Auth0", "auth0", HasDarkVariant: true);

    // ── Where notifications are posted ──
    public static readonly Brand Slack = new("Slack", "slack");
    public static readonly Brand Teams = new("Microsoft Teams", "teams");

    // ── How an API's contract is written ──
    public static readonly Brand OpenApi = new("OpenAPI", "openapi");
    public static readonly Brand AsyncApi = new("AsyncAPI", "asyncapi");
    public static readonly Brand GraphQL = new("GraphQL", "graphql");
    public static readonly Brand Grpc = new("gRPC", "grpc", HasDarkVariant: true);

    public static readonly Brand Soap = new("SOAP", "soap");

    // ── What reads the platform for a person ──
    public static readonly Brand ClaudeCode = new("Claude Code", "claude-code");
    public static readonly Brand Codex = new("Codex", "codex");
    public static readonly Brand Cursor = new("Cursor", "cursor", HasDarkVariant: true);
    public static readonly Brand VsCode = new("VS Code", "vscode");
}
