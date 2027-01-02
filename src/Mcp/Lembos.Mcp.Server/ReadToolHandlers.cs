using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using Lembos.Mcp.Server.Access;
using Lembos.Mcp.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Lembos.Mcp.Server;

/// <summary>Serves the read tools over MCP. Each person is offered only the ones they may use.</summary>
internal static class ReadToolHandlers
{
    private const string Instructions =
        """
        Lembos is this organization's internal developer platform. These tools read it as the person signed in, and
        none of them changes anything.
        For a component or a resource, start with componentOverview or resourceOverview: where it runs, its health,
        and its latest work. For how something works or is run, use searchDocumentation, then documentationPageText.
        A full name is namespace/name. Given only a short name, such as cart-service, search for it first, as with components.
        What an answer relates to comes as an id and a name; read it whole with the tool named after it.
        A list answers with short rows and, in next, the cursor to pass as after for the rows that follow.
        """;

    // Written for a model to read, not for a page: an apostrophe or a "<" stays itself.
    private static readonly JsonSerializerOptions Readable = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    extension(IServiceCollection services)
    {
        public void AddReadTools(string orchestrator)
        {
            services.AddHttpContextAccessor();
            services.AddSingleton(ReadToolCatalog.FromPublishedSchema());

            // Without the default retries: a spent limit is an answer for the agent, which says when to ask again.
#pragma warning disable EXTEXP0001 // The only way to leave out a default every client is given.
            services.AddHttpClient<IPublicApi, OrchestratorApi>(client =>
                {
                    client.BaseAddress = new Uri($"{orchestrator.TrimEnd('/')}/");
                    client.Timeout = TimeSpan.FromSeconds(30);
                })
                .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

            services.AddMcpServer(options =>
                {
                    options.ServerInfo = new Implementation
                    {
                        Name = "lembos",
                        Title = "Lembos",
                        Version = Version,
                        WebsiteUrl = "https://lembos.dev"
                    };
                    options.ServerInstructions = Instructions;
                })
                .WithHttpTransport()
                .WithListToolsHandler((request, _) => ValueTask.FromResult(List(request.Services!)))
                .WithCallToolHandler((request, cancellationToken) =>
                    CallAsync(request.Services!, request.Params!, cancellationToken));
        }
    }

    private static string Version =>
        typeof(ReadToolHandlers).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0] ?? "0.0.0-dev";

    private static ListToolsResult List(IServiceProvider services) => new()
    {
        // Left out, both mean the same list for everybody, which a gateway may then give to somebody else. Short,
        // because what a person may use changes.
        CacheScope = CacheScope.Private,
        TimeToLive = TimeSpan.FromMinutes(1),
        Tools =
        [
            .. services.GetRequiredService<ReadToolCatalog>()
                .OfferedTo(AccessOf(services).Permissions)
                .Select(tool => new Tool
                {
                    Name = tool.Name,
                    Title = tool.Title,
                    Description = tool.Description,
                    InputSchema = tool.InputSchema,
                    Annotations = new ToolAnnotations { ReadOnlyHint = true, OpenWorldHint = false }
                })
        ]
    };

    private static async ValueTask<CallToolResult> CallAsync(
        IServiceProvider services, CallToolRequestParams call, CancellationToken cancellationToken)
    {
        var permissions = AccessOf(services).Permissions;

        // One answer for a tool that does not exist and one this person is not offered, as for anything unreadable.
        if (services.GetRequiredService<ReadToolCatalog>().Find(call.Name, permissions) is not { } tool)
        {
            throw new McpProtocolException(
                $"There is no tool '{call.Name}' for this person.", McpErrorCode.InvalidParams);
        }

        ReadToolAnswer answer;

        try
        {
            answer = await ReadToolCall.RunAsync(
                tool,
                call.Arguments?.ToDictionary() ?? [],
                permissions,
                services.GetRequiredService<IPublicApi>(),
                cancellationToken);
        }
        catch (PublicApiUnavailableException error)
        {
            answer = ReadToolAnswer.Refused("UNAVAILABLE", error.Message);
        }

        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = answer.Content.ToJsonString(Readable) }],
            IsError = answer.IsRefusal
        };
    }

    private static DelegatedAccess AccessOf(IServiceProvider services) =>
        services.GetRequiredService<IHttpContextAccessor>().HttpContext?.Features.Get<DelegatedAccess>()
        ?? throw new InvalidOperationException("The request reached a tool without a person's access.");
}
