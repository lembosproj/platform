using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Reference;

public partial class ApiGettingStarted : ComponentBase
{
    [Inject] private PlatformApiAddress Address { get; set; } = null!;

    [Inject] private PortalInterop Interop { get; set; } = null!;

    /// <summary>Which value was copied last, so only its button says so.</summary>
    private string? _copied;

    /// <summary>A small query anybody who may read APIs can run, against this installation's address.</summary>
    protected string FirstRequest =>
        $$"""
        curl -s {{Address.GraphQLUrl ?? "https://<api-address>/graphql"}} \
          -H "Authorization: Bearer $TOKEN" \
          -H "Content-Type: application/json" \
          -d '{"query":"{ apis(first: 5) { totalCount nodes { qualifiedName } } }"}'
        """;

    private async Task CopyAsync(string what, string text) =>
        _copied = await Interop.CopyTextAsync(text) ? what : null;
}
