using Lembos.Components.Icons;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Reference;

public partial class ApiGettingStarted : ComponentBase
{
    [Inject] private PlatformApiAddress Address { get; set; } = null!;

    [Inject] private PortalInterop Interop { get; set; } = null!;

    /// <summary>Which value was copied last, so only its button says so.</summary>
    private string? _copied;

    private IReadOnlyList<AiToolSettings> _aiTools = [];

    private IReadOnlyList<SwitchOption<string>> _toolOptions = [];

    /// <summary>The tool whose settings are shown; null where the installation runs no MCP server.</summary>
    private AiToolSettings? _aiTool;

    protected override void OnInitialized()
    {
        if (Address.McpUrl is not { } url)
            return;

        _aiTools = AiToolSettings.For(url);
        _toolOptions = [.. _aiTools.Select(tool => new SwitchOption<string>(tool.Tool, tool.Tool))];
        _aiTool = _aiTools[0];
    }

    private Brand? BrandOf(string tool) => _aiTools.First(each => each.Tool == tool).Brand;

    private void ChooseTool(string name)
    {
        _aiTool = _aiTools.First(tool => tool.Tool == name);
        _copied = null;
    }

    /// <summary>A small query anybody who may read APIs can run, against this installation's address.</summary>
    protected string FirstRequest =>
        $$"""
        curl -s {{Address.GraphQLUrl ?? "https://<api-address>/graphql"}} \
          -H "Authorization: Bearer $TOKEN" \
          -H "Content-Type: application/json" \
          -d '{"query":"{ apis { nodes { qualifiedName } } }"}'
        """;

    private async Task CopyAsync(string what, string text) =>
        _copied = await Interop.CopyTextAsync(text) ? what : null;
}
