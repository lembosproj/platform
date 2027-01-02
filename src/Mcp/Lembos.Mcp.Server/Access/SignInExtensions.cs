using Lembos.Core.Authorization;
using Lembos.Identity.Client;
using Lembos.Mcp.Server.Configuration;
using Microsoft.Net.Http.Headers;
using ModelContextProtocol.AspNetCore.Authentication;
using OpenIddict.Validation.AspNetCore;

namespace Lembos.Mcp.Server.Access;

/// <summary>How a person's AI tool signs in, and how this server then reads for the person.</summary>
internal static class SignInExtensions
{
    /// <summary>The scope and the audience of a token for this server. No other service accepts it (ADR006).</summary>
    public const string Scope = "mcp";

    private static readonly TimeSpan IdentityCallTimeout = TimeSpan.FromSeconds(10);

    extension(IServiceCollection services)
    {
        public void AddSignIn(McpServerConfiguration config)
        {
            // The token is checked here, by its signature, rather than by introspection as the Orchestrator does. It is
            // good for one thing, the exchange, and Identity checks the person and the token again there.
            services.AddOpenIddict().AddValidation(options =>
            {
                options.SetIssuer(config.Identity.Url);
                options.AddAudiences(Scope);
                options.UseSystemNetHttp().ConfigureHttpClient(client => client.Timeout = IdentityCallTimeout);
                options.UseAspNetCore();
            });

            services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
                    options.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme;
                })
                .AddMcp(options =>
                {
                    options.ResourceMetadata = new()
                    {
                        Resource = config.Mcp.Resource.AbsoluteUri,
                        ResourceName = "Lembos",
                        AuthorizationServers = { config.Identity.Url },
                        ScopesSupported = [Scope],
                        BearerMethodsSupported = ["header"]
                    };
                });
            services.AddAuthorization();

            // Without the default retries: a request waits for this, and a tool told to try again does so itself.
#pragma warning disable EXTEXP0001 // The only way to leave out a default every client is given.
            services.AddHttpClient(nameof(TokenExchange), client => client.Timeout = IdentityCallTimeout)
                .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(provider => new TokenExchange(
                ClientCredential.Key(
                    BuiltInServiceAccounts.AgentRunner.ClientId,
                    SigningKey.FromPem(config.Identity.AgentRunnerPrivateKey)),
                () => new TokenClient(
                    provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(TokenExchange)),
                    new Uri(config.Identity.Url)),
                provider.GetRequiredService<ILogger<TokenExchange>>(),
                provider.GetRequiredService<TimeProvider>()));
        }
    }

    extension(WebApplication app)
    {
        /// <summary>Signs the request in, and names the scope to ask for when it is not.</summary>
        public void UseSignIn()
        {
            app.Use(async (context, next) =>
            {
                // The SDK's challenge says where to read about this server, and not which scope to ask for.
                context.Response.OnStarting(() =>
                {
                    var challenge = context.Response.Headers[HeaderNames.WWWAuthenticate].ToString();

                    if (challenge.StartsWith("Bearer ", StringComparison.Ordinal) && !challenge.Contains("scope="))
                        context.Response.Headers[HeaderNames.WWWAuthenticate] = $"{challenge}, scope=\"{Scope}\"";

                    return Task.CompletedTask;
                });

                await next(context);
            });

            app.UseAuthentication();
            app.UseMiddleware<DelegatedAccessMiddleware>();
            app.UseAuthorization();
        }
    }
}
