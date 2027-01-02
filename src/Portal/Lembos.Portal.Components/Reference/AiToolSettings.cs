using Lembos.Components.Icons;

namespace Lembos.Portal.Components.Reference;

/// <summary>What one AI tool needs to connect to the platform's MCP server, ready to copy.</summary>
/// <param name="Tool">The tool, by the name its maker gives it.</param>
/// <param name="Brand">The tool's mark; null for a tool this page does not name.</param>
/// <param name="Where">Where the text goes.</param>
/// <param name="Text">A command to run, or the settings to add.</param>
public sealed record AiToolSettings(string Tool, Brand? Brand, string Where, string Text)
{
    /// <summary>The public client every AI tool signs in through (ADR006).</summary>
    public const string ClientId = "lembos-mcp";

    public static IReadOnlyList<AiToolSettings> For(string mcpUrl) =>
    [
        new("Claude Code", LembosBrands.ClaudeCode, "Run this in a terminal, then /mcp in Claude Code to sign in.",
            $"claude mcp add --transport http --client-id {ClientId} lembos {mcpUrl}"),
        new("Codex", LembosBrands.Codex, "Run this in a terminal.",
            $"codex mcp add lembos --url {mcpUrl} --oauth-client-id {ClientId}"),
        new("Cursor", LembosBrands.Cursor, "Add this to ~/.cursor/mcp.json.",
            $$"""
            {
              "mcpServers": {
                "lembos": {
                  "url": "{{mcpUrl}}",
                  "auth": { "CLIENT_ID": "{{ClientId}}", "scopes": ["mcp", "offline_access"] }
                }
              }
            }
            """),
        new("VS Code", LembosBrands.VsCode, "Add this to .vscode/mcp.json, or to your user mcp.json.",
            $$"""
            {
              "servers": {
                "lembos": {
                  "type": "http",
                  "url": "{{mcpUrl}}",
                  "oauth": { "clientId": "{{ClientId}}" }
                }
              }
            }
            """),
        new("Another tool", null, "Give it the address and the client id. There is no client secret.",
            $"Address:   {mcpUrl}\nClient id: {ClientId}")
    ];
}
