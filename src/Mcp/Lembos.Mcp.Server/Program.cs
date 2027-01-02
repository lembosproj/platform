using Lembos.Mcp.Server;
using Lembos.Mcp.Server.Access;
using Lembos.Mcp.Server.Configuration;
using Lembos.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

var config = builder.AddMcpServerConfiguration();

builder.AddHeadersForwarding();
builder.Services.AddSignIn(config);
builder.Services.AddReadTools(config.Services.Orchestrator);

// A call is a tool's name and a few arguments.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 1024 * 1024);

var app = builder.Build();

app.UseApiSecurityHeaders();
app.UseOriginGuard(config.Mcp.Url);
app.UseSignIn();

app.MapDefaultEndpoints();
app.MapMcp(McpConfig.Path).RequireAuthorization();

app.Run();
