using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using Lembos.Components.Services;
using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Reference;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Notifications;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A renderer with everything a Portal page injects, so a test names only what it is about.
/// </summary>
/// <remarks>
/// The orchestrator and the transcript stream are <see cref="Inert"/>: a page rendered here asks for its data
/// and is told the entity does not exist, unless a test registers something that says otherwise. The activity
/// hub records what a page follows and delivers nothing.
/// <para>
/// Interactive, because that is how every Portal page runs. <see cref="EntityDetailPageBase{TEntity}"/> opens a
/// URL-named dialog only once interactive, and a renderer that reported prerendering would hide that path.
/// </para>
/// </remarks>
public abstract class PortalTestContext : BunitContext
{
    protected BunitAuthorizationContext Authorization { get; }

    /// <summary>What every rendered component followed, so a test can say what a page keeps up with.</summary>
    protected RecordingActivityHub ActivityHub { get; } = new();

    /// <summary>What every client operation was executed with, in order — the inputs a sheet sent.</summary>
    protected List<object> Sent { get; } = [];

    /// <summary>
    /// What a read answers, by its result's data type — for a sheet that reads before it can send. Anything not named
    /// here is the inert answer.
    /// </summary>
    protected Dictionary<Type, object> Answers { get; } = [];

    /// <summary>
    /// What the server says when it refuses a command, by its result's data type. Anything not named here succeeds.
    /// </summary>
    protected Dictionary<Type, string> Refusals { get; } = [];

    /// <summary>The MCP server the installation runs, or null for none.</summary>
    protected virtual string? McpUrl => "https://mcp.test/mcp";

    protected PortalTestContext()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddMudServices();
        Services.AddScoped<BreadcrumbService>();
        Services.AddScoped(_ => Inert.Of<ICookieService>());
        Services.AddScoped<LayoutService>();
        Services.AddSingleton<BrowserTimeProvider>();
        Services.AddScoped<PortalInterop>();
        Services.AddScoped<DialogKeyRegistry>();
        Services.AddSingleton(new UserManagementPolicy(new UserManagementConfig()));
        Services.AddSingleton(Inert.Of<IOrchestratorClient>(
            Sent.Add, type => Answers.GetValueOrDefault(type), type => Refusals.GetValueOrDefault(type)));
        Services.AddSingleton<IEntityActivityHub>(ActivityHub);
        Services.AddScoped<EditedEntity>();
        Services.AddScoped<PageActivity>();
        Services.AddSingleton(Inert.Of<IExecutionLogStream>());
        Services.AddScoped<InboxFeed>();
        Services.AddSingleton(Inert.Of<ISpecDocumentFetcher>());
        Services.AddScoped(_ => new ApiConsoleRunner(Inert.Of<IHttpClientFactory>()));
        Services.AddSingleton(new PlatformApiAddress("https://orchestrator.test/graphql", McpUrl));

        Authorization = AddAuthorization();
        Authorization.SetAuthorized("reader@lembos.test");

        // Last: it resolves the renderer, after which nothing more can be registered.
        SetRendererInfo(new RendererInfo("Server", isInteractive: true));
    }

    /// <summary>Signs the reader in holding exactly these permissions.</summary>
    protected void Holding(params string[] permissions) =>
        Authorization.SetClaims([.. permissions.Select(permission => new Claim(LembosClaims.Permission, permission))]);

    protected NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    /// <summary>The query string the page has written, without the leading '?'.</summary>
    protected string Query => new Uri(Navigation.Uri).Query.TrimStart('?');
}
