using Bunit;
using Bunit.Rendering;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using CredentialPage = Lembos.Portal.Components.Platform.Credentials.Detail;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A webhook's signing key on the credential pages: rotated here through its webhook, which generates the key, and
/// otherwise its webhook's (ADR020).
/// </summary>
[TestClass]
public class SigningKeyCredentialTests : PortalTestContext
{
    private static readonly Guid CredentialId = Guid.CreateVersion7();
    private static readonly Guid GroupId = Guid.CreateVersion7();
    private static readonly Guid WebhookId = Guid.CreateVersion7();

    private IRenderedComponent<MudPopoverProvider> _popovers = null!;
    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private IRenderedComponent<ContainerFragment> Render(string? dialog = null, string type = "SigningKey", bool changesTheGroup = true)
    {
        Holding(changesTheGroup
            ? [PermissionNames.InfrastructureCredentialsRead, PermissionNames.InfrastructureCredentialsWrite, PermissionNames.OrganizationGroupsWrite]
            : [PermissionNames.InfrastructureCredentialsRead, PermissionNames.InfrastructureCredentialsWrite]);

        Answers[typeof(IGetCredentialResult)] = Stub.Of<IGetCredentialResult>(new
        {
            Credential = type == "SigningKey"
                ? (IGetCredential_Credential)Stub.Of<IGetCredential_Credential_SigningKeyCredential>(new
                {
                    Id = CredentialId,
                    Name = "incident-bot",
                    Namespace = "webhooks",
                    QualifiedName = "webhooks/incident-bot",
                    Type = type,
                    Origin = Stub.Of<IGetCredential_Credential_Origin_PortalOrigin>(new { IsEditable = true }),
                    CanBeChecked = false,
                    Purposes = new[] { "Webhook" },
                    IdentityCheck = Stub.For<IGetCredential_Credential>("IdentityCheck", new { }),
                    Owner = Stub.For<IGetCredential_Credential>("Owner", new { Id = GroupId, Name = "Runtime Squad" }),
                    Webhook = Stub.For<ISigningKeyWebhookFields>("Webhook", new { Id = WebhookId, GroupId, Name = "Incident bot" })
                })
                : Stub.Of<IGetCredential_Credential_HttpsTokenCredential>(new
                {
                    Id = CredentialId,
                    Name = "incident-bot",
                    Namespace = "webhooks",
                    QualifiedName = "webhooks/incident-bot",
                    Type = type,
                    Origin = Stub.Of<IGetCredential_Credential_Origin_PortalOrigin>(new { IsEditable = true }),
                    CanBeChecked = true,
                    Purposes = new[] { "Webhook" },
                    IdentityCheck = Stub.For<IGetCredential_Credential>("IdentityCheck", new { }),
                    Owner = Stub.For<IGetCredential_Credential>("Owner", new { Id = GroupId, Name = "Runtime Squad" })
                })
        });

        _popovers = Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();

        Navigation.NavigateTo($"{EntityTypes.Credentials.HrefFor(CredentialId)}{(dialog is null ? "" : $"?dialog={dialog}")}");
        var page = Render(builder =>
        {
            builder.OpenComponent<CredentialPage>(0);
            builder.AddComponentParameter(1, nameof(EntityDetailPageBase<object>.Id), CredentialId);
            builder.CloseComponent();
        });
        page.WaitForAssertion(() => Assert.Contains("webhooks/incident-bot", page.Markup));

        return page;
    }

    private async Task<List<string>> ActionsAsync(IRenderedComponent<ContainerFragment> page)
    {
        await page.Find("button.filter-pill").ClickAsync(new MouseEventArgs());

        _popovers.WaitForAssertion(() => Assert.IsNotEmpty(_popovers.FindAll(".mud-menu-item")));
        return [.. _popovers.FindAll(".mud-menu-item").Select(item => item.TextContent.Trim())];
    }

    // Why: nothing answers for a signing key, so a check of one is always refused. Its Activity would list nothing, ever,
    // and its one act, Check now, would only lead to that refusal; another credential keeps both.
    [TestMethod]
    public void ASigningKey_HasNoActivityTab_AndNoCheckNow()
    {
        var key = Render();

        Assert.IsFalse(key.FindAll(".mud-tab").Any(tab => tab.TextContent.Contains("Activity")));
        Assert.DoesNotContain("Check now", key.Markup);
    }

    [TestMethod]
    public void ACredentialThatCanBeChecked_KeepsItsActivityTab()
    {
        var token = Render(type: "HttpsToken");

        token.WaitForAssertion(() => Assert.IsTrue(token.FindAll(".mud-tab").Any(tab => tab.TextContent.Contains("Activity"))));
    }

    // Why: a key typed in as a secret would be one the platform did not generate, and the webhook keeps it with its group
    // and removes it with itself — so its Rotate is the webhook's, which generates the key, and the other two are refused.
    // Offered here, each would be a sheet whose every answer is a refusal.
    [TestMethod]
    public async Task ItsActions_RotateThroughItsWebhook_AndLeaveOutChangeOwnerAndRemove()
    {
        var items = await ActionsAsync(Render());

        Assert.Contains("Rotate", items);
        Assert.Contains("Rename", items);
        Assert.DoesNotContain("Rotate secret", items);
        Assert.DoesNotContain("Change owner", items);
        Assert.DoesNotContain("Remove", items);
    }

    // Why: rotating is the webhook's command, which the server lets only those who may change its group send.
    [TestMethod]
    public async Task ItsRotate_IsNotOffered_ToWhoeverMayNotChangeTheGroup()
    {
        var items = await ActionsAsync(Render(changesTheGroup: false));

        Assert.DoesNotContain("Rotate", items);
    }

    // Why: the key is replaced, not added to — an endpoint told only "here is a new key" refuses everything signed with
    // the old one until it switches, unless the sheet says the old one goes on signing for a day.
    [TestMethod]
    public async Task RotatingIt_ShowsTheNewKeyOnce_AndThatTheOldOneSignsForADay()
    {
        // Given
        Answers[typeof(IRotateWebhookSigningKeyResult)] = Stub.Of<IRotateWebhookSigningKeyResult>(new
        {
            RotateWebhookSigningKey = Stub.For<IRotateWebhookSigningKeyResult>("RotateWebhookSigningKey", new
            {
                WebhookSigningKey = Stub.ForNested<IRotateWebhookSigningKeyResult>(
                    "RotateWebhookSigningKey", "WebhookSigningKey", new { WebhookId, SigningKey = "whsec_bmV3a2V5" })
            })
        });
        Render(dialog: "rotate-key");
        _dialogs.WaitForAssertion(() => Assert.Contains("beside the new one for a day", _dialogs.Markup));

        // When
        await _dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Rotate").ClickAsync(new MouseEventArgs());

        // Then
        _dialogs.WaitForAssertion(() =>
        {
            Assert.Contains("whsec_bmV3a2V5", _dialogs.Markup);
            Assert.Contains("this key and the previous one", _dialogs.Markup);
        });
        Assert.Contains(WebhookId, Sent.OfType<Guid>().ToList());
    }

    // Why: a link to its Remove opens nothing rather than a confirmation the server refuses.
    [TestMethod]
    public void ALinkToItsRemove_OpensNothing()
    {
        Render(dialog: "remove");

        Assert.DoesNotContain("Remove webhooks/incident-bot?", _dialogs.Markup);
    }

    // Why: the refusal is the signing key's alone; every other credential's Remove still opens from its address.
    [TestMethod]
    public void AnotherCredentialsRemove_StillOpensFromItsLink()
    {
        Render(dialog: "remove", type: "HttpsToken");

        _dialogs.WaitForAssertion(() => Assert.Contains("Remove webhooks/incident-bot?", _dialogs.Markup));
    }

    // Why: the key is only ever its webhook's; its page names the webhook and opens it, one click away.
    [TestMethod]
    public void ItsPage_OpensItsWebhook()
    {
        var page = Render();

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Where it is used", page.Markup);
            Assert.Contains("removed with the webhook", page.Markup);
            Assert.Contains($"href=\"{EntityTypes.Groups.HrefFor(GroupId)}?tab={TabKeys.Webhooks}&amp;webhook={WebhookId}\"", page.Markup);
        });
    }
}
