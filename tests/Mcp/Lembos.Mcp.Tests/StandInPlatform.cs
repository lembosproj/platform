using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Lembos.Mcp.Tests;

/// <summary>An Identity Server and an Orchestrator as the MCP server sees them, on a loopback port.</summary>
internal sealed class StandInPlatform : IAsyncDisposable
{
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "stand-in" };
    private readonly WebApplication _app;

    private StandInPlatform()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();

        _app.MapGet("/.well-known/openid-configuration", () => Results.Json(new
        {
            issuer = Url,
            jwks_uri = $"{Url}.well-known/jwks",
            token_endpoint = $"{Url}connect/token"
        }));
        _app.MapGet("/.well-known/jwks", () =>
        {
            var key = _key.Rsa.ExportParameters(includePrivateParameters: false);
            return Results.Json(new
            {
                keys = new[]
                {
                    new
                    {
                        kty = "RSA", use = "sig", alg = "RS256", kid = _key.KeyId,
                        n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent)
                    }
                }
            });
        });
        _app.MapPost("/connect/token", async (HttpRequest request) =>
        {
            Exchanges.Add((await request.ReadFormAsync()).ToDictionary(each => each.Key, each => each.Value.ToString()));

            return ExchangeStatus is StatusCodes.Status200OK
                ? Results.Json(new { access_token = DelegatedToken, token_type = "Bearer", expires_in = 300 })
                : Results.Json(new { error = ExchangeStatus is 400 ? "invalid_grant" : "server_error" }, statusCode: ExchangeStatus);
        });
        _app.MapPost("/graphql", async (HttpRequest request) =>
        {
            ApiTokens.Add(request.Headers.Authorization.ToString());
            Queries.Add((await request.ReadFromJsonAsync<JsonElement>()).GetProperty("query").GetString()!);
            return Results.Text(ApiAnswer, "application/graphql-response+json", statusCode: ApiStatus);
        });
    }

    public string Url { get; private set; } = "";

    public string[] Permissions { get; set; } = [PermissionNames.CatalogComponentsRead];

    public int ExchangeStatus { get; set; } = StatusCodes.Status200OK;

    public string ApiAnswer { get; set; } = """{"data":{"componentOverview":{"id":"1","name":"payments"}}}""";

    public int ApiStatus { get; set; } = StatusCodes.Status200OK;

    public ConcurrentBag<Dictionary<string, string>> Exchanges { get; } = [];

    public ConcurrentBag<string> ApiTokens { get; } = [];

    public ConcurrentBag<string> Queries { get; } = [];

    public string DelegatedToken => field ??= Token("lembos-orchestrator", new() { [LembosClaims.Permission] = Permissions });

    public static async Task<StandInPlatform> StartAsync(CancellationToken cancellationToken)
    {
        var platform = new StandInPlatform();
        await platform._app.StartAsync(cancellationToken);

        var addresses = platform._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        platform.Url = $"{addresses.Addresses.Single()}/";
        return platform;
    }

    /// <summary>A token a person's AI tool holds after signing in.</summary>
    public string PersonsToken(string audience = "mcp", bool agreed = true, string? issuer = null) => Token(
        audience,
        agreed ? new() { [LembosClaims.MayAct] = new Dictionary<string, object> { ["client_id"] = "agent-runner" } } : [],
        issuer);

    private string Token(string audience, Dictionary<string, object> claims, string? issuer = null)
    {
        claims["sub"] = Guid.NewGuid().ToString();
        claims["jti"] = Guid.NewGuid().ToString();

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            TokenType = "at+jwt",
            Issuer = issuer ?? Url,
            Audience = audience,
            Claims = claims,
            IssuedAt = DateTime.UtcNow,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256)
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _key.Rsa.Dispose();
    }
}
