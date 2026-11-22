using System.IO.Compression;
using System.Text.Json.Nodes;
using Bunit;
using Bunit.Rendering;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Credentials;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using CredentialPage = Lembos.Portal.Components.Platform.Credentials.Detail;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The installation's Teams bot on its credential page (ADR019): who it is, where it posts, and the Teams app a Teams
/// admin uploads for it.
/// </summary>
[TestClass]
public class TeamsBotCredentialTests : PortalTestContext
{
    private const string AppId = "55555555-5555-5555-5555-555555555555";
    private const string TenantId = "00000000-0000-0000-0000-000000000001";

    private static readonly Guid CredentialId = Guid.CreateVersion7();

    private IRenderedComponent<MudPopoverProvider> _popovers = null!;

    private IRenderedComponent<ContainerFragment> Render(params string[] permissions)
    {
        Holding(permissions);

        Answers[typeof(IGetCredentialResult)] = Stub.Of<IGetCredentialResult>(new
        {
            // Its own type, with that type's fields, as the page reads them off the type's fragment.
            Credential = Stub.Of<IGetCredential_Credential_TeamsBotCredential>(new
            {
                Id = CredentialId,
                Name = "teams",
                Namespace = "platform",
                QualifiedName = "platform/teams",
                Type = "TeamsBot",
                Origin = Stub.Of<IGetCredential_Credential_Origin_InstallationOrigin>(new { IsEditable = false }),
                Purposes = new[] { "Notifications" },
                Issuer = $"https://login.microsoftonline.com/{TenantId}",
                AppId,
                TenantId,
                IdentityCheck = Stub.For<IGetCredential_Credential>("IdentityCheck", new { }),
                Owner = Stub.For<IGetCredential_Credential>("Owner", new { Id = Guid.CreateVersion7(), Name = "Platform" })
            })
        });

        _popovers = Render<MudPopoverProvider>();
        Render<MudDialogProvider>();

        Navigation.NavigateTo(EntityTypes.Credentials.HrefFor(CredentialId));
        var page = Render(builder =>
        {
            builder.OpenComponent<CredentialPage>(0);
            builder.AddComponentParameter(1, nameof(EntityDetailPageBase<object>.Id), CredentialId);
            builder.CloseComponent();
        });
        page.WaitForAssertion(() => Assert.Contains("platform/teams", page.Markup));

        return page;
    }

    private async Task<List<string>> ActionsAsync(IRenderedComponent<ContainerFragment> page)
    {
        await page.Find("button.filter-pill").ClickAsync(new MouseEventArgs());

        _popovers.WaitForAssertion(() => Assert.IsNotEmpty(_popovers.FindAll(".mud-menu-item")));
        return [.. _popovers.FindAll(".mud-menu-item").Select(item => item.TextContent.Trim())];
    }

    // Why: the bot is known in Teams and in Entra by its app id and tenant; a page that drew it as an Entra app, or as
    // a key with no mark, would send an administrator looking for it in the wrong admin center.
    [TestMethod]
    public void ItsPage_SaysWhoTheBotIs_UnderTeamsMark()
    {
        var page = Render(PermissionNames.InfrastructureCredentialsRead);

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Teams Bot", page.FindAll(".brand-icon").Select(mark => mark.TextContent.Trim()).ToList());
            Assert.Contains("brands/teams.svg", page.Markup);
            Assert.Contains("App ID", page.Markup);
            Assert.Contains(AppId, page.Markup);
            Assert.Contains(TenantId, page.Markup);
            Assert.Contains("posts the platform's notifications in Teams", page.Markup);
            Assert.DoesNotContain("Nothing fetches with it", page.Markup);
        });
    }

    // Why: the installation declares the bot, so nothing here may change it; the app package only reads it, and is the
    // one thing an administrator comes to this page for.
    [TestMethod]
    public async Task ItsOneAction_IsDownloadingTheTeamsApp_EvenForWhoeverMayChangeCredentials()
    {
        var items = await ActionsAsync(Render(
            PermissionNames.InfrastructureCredentialsRead, PermissionNames.InfrastructureCredentialsWrite));

        Assert.AreSequenceEqual(["Download Teams app"], items);
    }

    // Why: the package names the bot and the Portal it points at; one built with anything else uploads and never posts.
    [TestMethod]
    public async Task DownloadingTheTeamsApp_SavesTheBotsPackage_ForThisPortal()
    {
        // Given
        var module = JSInterop.SetupModule("./_content/Lembos.Portal.Components/js/portal.js");
        module.SetupVoid("downloadFile", _ => true).SetVoidResult();
        var page = Render(PermissionNames.InfrastructureCredentialsRead);
        await ActionsAsync(page);

        // When
        await _popovers.FindAll(".mud-menu-item").Single(item => item.TextContent.Trim() == "Download Teams app")
            .ClickAsync(new MouseEventArgs());

        // Then
        var download = module.VerifyInvoke("downloadFile");
        Assert.AreEqual(TeamsAppPackage.FileName, download.Arguments[0]);
        Assert.AreEqual("application/zip", download.Arguments[2]);

        var content = ((MemoryStream)((DotNetStreamReference)download.Arguments[1]!).Stream).ToArray();
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        using var manifest = zip.GetEntry(TeamsAppPackage.Manifest)!.Open();
        var json = JsonNode.Parse(manifest)!;
        Assert.AreEqual(AppId, json["bots"]![0]!["botId"]!.GetValue<string>());
        Assert.AreEqual(new Uri(Navigation.BaseUri).Host, json["validDomains"]![0]!.GetValue<string>());
    }
}
