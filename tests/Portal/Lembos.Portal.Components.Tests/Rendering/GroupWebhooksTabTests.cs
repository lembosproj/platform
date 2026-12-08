using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Organization.Groups.Webhooks;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A group's Webhooks tab (ADR020): its rows and the one open beside them as a member reads them, and the key that adding
/// answers once.
/// </summary>
[TestClass]
public class GroupWebhooksTabTests : PortalTestContext
{
    private static readonly Guid GroupId = Guid.CreateVersion7();
    private static readonly Guid WebhookId = Guid.CreateVersion7();
    private static readonly Guid SigningKeyId = Guid.CreateVersion7();

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private static readonly Guid Production = Guid.CreateVersion7();
    private static readonly Guid Payments = Guid.CreateVersion7();

    private static object Webhook(
        string connection = WebhookConnections.Connected,
        string? answered = null,
        bool paused = false,
        object[]? environments = null,
        object[]? subjects = null) => new
        {
            Id = WebhookId,
            GroupId,
            Name = "Incident bot",
            Url = "https://hooks.acme.test/lembos",
            EventTypes = new[] { "dev.lembos.workflow.group.failed", "dev.lembos.check.failed", "dev.lembos.check.recovered" },
            IncludeSubgroups = true,
            Environments = Stub.ListFor<IWebhookFields>("Environments", environments ?? []),
            Subjects = Stub.ListFor<IWebhookFields>("Subjects", subjects ?? []),
            IsPaused = paused,
            Connection = connection,
            SigningKeyId,
            ConnectionMessage = answered,
            Audit = Stub.For<IWebhookFields>("Audit", new { ConcurrencyToken = 7L })
        };

    private IRenderedComponent<GroupWebhooksTab> Render(string[] permissions, params object[] webhooks)
    {
        Holding(permissions);

        Answers[typeof(IGetWebhookEventTypesResult)] = Stub.Of<IGetWebhookEventTypesResult>(new
        {
            WebhookEventTypes = WebhookVocabularyTests.Catalog
        });
        Answers[typeof(IGetGroupWebhooksResult)] = Stub.Of<IGetGroupWebhooksResult>(new
        {
            GroupWebhooks = Stub.ListFor<IGetGroupWebhooksResult>("GroupWebhooks", webhooks)
        });
        Answers[typeof(IListWebhookDeliveriesResult)] = Stub.Of<IListWebhookDeliveriesResult>();

        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();

        return Render<GroupWebhooksTab>(parameters => parameters
            .Add(tab => tab.GroupId, GroupId)
            .Add(tab => tab.GroupName, "Runtime Squad"));
    }

    private IRenderedComponent<GroupWebhooksTab> RenderAsWriter(params object[] webhooks) =>
        Render([PermissionNames.OrganizationGroupsRead, PermissionNames.OrganizationGroupsWrite], webhooks);

    private void Open(string dialog) =>
        Navigation.NavigateTo($"{EntityTypes.Groups.HrefFor(GroupId)}?tab={TabKeys.Webhooks}&dialog={dialog}&for={WebhookId}");

    private void OpenTheWebhook() => Navigation.NavigateTo(WebhookLinks.Open(GroupId, WebhookId));

    private Task Press(string label) =>
        _dialogs.FindAll("button").Single(button => button.TextContent.Contains(label)).ClickAsync(new MouseEventArgs());

    // Why: nine chips per row would bury the one fact a member came for; a family taken whole is "All checks", and one
    // taken in part names what it is sent. The acts are the open webhook's, as a version's are.
    [TestMethod]
    public void ARow_SaysItsEventsByFamily_AndItsStateInAWord()
    {
        var tab = RenderAsWriter(Webhook());

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("Workflow groups: failed · All checks", tab.Markup);
            Assert.Contains("Sending", tab.Markup);
            Assert.IsEmpty(tab.FindAll("button[aria-label='Edit Incident bot']"));
        });
    }

    [TestMethod]
    public void TheWebhookOpen_OffersItsActs_ToWhoeverMayChangeTheGroup()
    {
        OpenTheWebhook();
        var tab = RenderAsWriter(Webhook());

        tab.WaitForAssertion(() =>
        {
            Assert.IsNotEmpty(tab.FindAll("button[aria-label='Edit Incident bot']"));
            Assert.Contains("https://hooks.acme.test/lembos", tab.Markup);
            Assert.Contains("Deliveries", tab.Markup);
        });
    }

    // Why: a webhook has no code to enter, so "waiting" alone would send the reader looking for one; what its endpoint
    // answered the test event is the one thing that says what to fix.
    [TestMethod]
    public void APendingWebhook_WaitsForItsEndpoint_AndSaysWhatItAnswered()
    {
        OpenTheWebhook();
        var tab = RenderAsWriter(Webhook(WebhookConnections.Pending, answered: "Answered 404 Not Found."));

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("Waiting", tab.Markup);
            Assert.Contains("Its endpoint answered: Answered 404 Not Found.", tab.Markup);
            Assert.DoesNotContain(">Sending<", tab.Markup);
        });
    }

    // Why: a member who may not change the group still reads what it sends where — the webhook open with its delivery
    // log — and is offered nothing the server would refuse.
    [TestMethod]
    public void AReader_OpensAWebhook_AndIsOfferedNoChange()
    {
        OpenTheWebhook();
        var tab = Render([PermissionNames.OrganizationGroupsRead], Webhook());

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("Deliveries", tab.Markup);
            Assert.IsEmpty(tab.FindAll("button[aria-label='Edit Incident bot']"));
            Assert.DoesNotContain("Add webhook", tab.Markup);
        });
    }

    // Why: the key is a credential of its own, and the only way to its page — its audit of every time it was issued — is
    // from the webhook it signs for; a reader who may not read credentials is not shown a link the page would refuse.
    [TestMethod]
    public void TheWebhookOpen_LinksToItsSigningKey_ForWhoeverMayReadCredentials()
    {
        OpenTheWebhook();
        var reader = Render([PermissionNames.OrganizationGroupsRead, PermissionNames.InfrastructureCredentialsRead], Webhook());

        reader.WaitForAssertion(() =>
            Assert.Contains($"href=\"{EntityTypes.Credentials.HrefFor(SigningKeyId)}\"", reader.Markup));
    }

    [TestMethod]
    public void TheWebhookOpen_ShowsNoLinkToItsSigningKey_ToWhoeverMayNotReadCredentials()
    {
        OpenTheWebhook();
        var reader = Render([PermissionNames.OrganizationGroupsRead], Webhook());

        reader.WaitForAssertion(() =>
        {
            Assert.Contains("Signing key", reader.Markup);
            Assert.DoesNotContain(EntityTypes.Credentials.HrefFor(SigningKeyId), reader.Markup);
        });
    }

    [TestMethod]
    public void NoWebhooks_SaysWhatOneIsFor()
    {
        var tab = RenderAsWriter();

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("No webhooks", tab.Markup);
            Assert.Contains("signed, so it can tell they came from Lembos", tab.Markup);
        });
    }

    // Why: adding answers the key the only time it exists outside the platform. A sheet that closed on success without
    // showing it would leave an endpoint that can verify nothing, and the reader no way to know.
    [TestMethod]
    public async Task AddingAWebhook_ShowsItsSigningKey_Once()
    {
        // Given
        Open("add-webhook");
        Answers[typeof(IAddGroupWebhookResult)] = Stub.Of<IAddGroupWebhookResult>(new
        {
            AddGroupWebhook = Stub.For<IAddGroupWebhookResult>("AddGroupWebhook", new
            {
                WebhookSigningKey = Stub.ForNested<IAddGroupWebhookResult>(
                    "AddGroupWebhook", "WebhookSigningKey", new { WebhookId, SigningKey = "whsec_c2VjcmV0" })
            })
        });
        RenderAsWriter();
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("input[type=url]")));

        // When
        await _dialogs.Find("input[type=text]").ChangeAsync(new ChangeEventArgs { Value = "Incident bot" });
        await _dialogs.Find("input[type=url]").InputAsync(new ChangeEventArgs { Value = "https://hooks.acme.test/lembos" });
        await _dialogs.FindAll("input[type=checkbox]")[1].ChangeAsync(new ChangeEventArgs { Value = true });
        await Press("Add and send a test event");

        // Then
        _dialogs.WaitForAssertion(() =>
        {
            Assert.Contains("whsec_c2VjcmV0", _dialogs.Markup);
            Assert.Contains("Shown once", _dialogs.Markup);
        });

        var sent = Sent.OfType<AddGroupWebhookInput>().Single();
        Assert.AreEqual(GroupId, sent.GroupId);
        Assert.AreEqual("https://hooks.acme.test/lembos", sent.Url);
        Assert.AreSequenceEqual(["dev.lembos.workflow.group.awaiting-approval"], sent.EventTypes.ToList());
    }

    // Why: the sheet sends the version it opened on, so a change somebody else saved in the meantime is refused rather
    // than silently overwritten (ADR008).
    [TestMethod]
    public async Task Changing_SendsTheVersionTheSheetOpenedOn()
    {
        // Given
        Open("change-webhook");
        RenderAsWriter(Webhook());
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("input[type=url]")));

        // When
        await Press("Save");

        // Then
        var sent = Sent.OfType<UpdateGroupWebhookInput>().Single();
        Assert.AreEqual(7L, sent.ExpectedConcurrencyToken);
        Assert.AreEqual(WebhookId, sent.Id);
        Assert.AreSequenceEqual(
            ["dev.lembos.workflow.group.failed", "dev.lembos.check.failed", "dev.lembos.check.recovered"], sent.EventTypes.ToList());
    }

    // Why: a narrowed webhook hears less than its families say; a row that did not say so would answer "why did nothing
    // arrive" with chips claiming every group. The webhook open names every pick, a removed one too.
    [TestMethod]
    public void ARow_SaysWhatItIsNarrowedTo()
    {
        OpenTheWebhook();
        var tab = RenderAsWriter(Webhook(
            environments: [new { Type = "environment", Id = Production, Name = "northwind/production" }],
            subjects:
            [
                new { Type = "component", Id = Payments, Name = "northwind/payments" },
                new { Type = "component", Id = Guid.CreateVersion7(), Name = "northwind/ledger" },
                new { Type = "resource", Id = Guid.CreateVersion7(), Name = (string?)null }
            ]));

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("In northwind/production", tab.Markup);
            Assert.Contains("About northwind/payments, northwind/ledger and 1 more", tab.Markup);
            Assert.Contains("a removed resource", tab.Markup);
        });
    }

    // Why: the change sheet sends the whole webhook; one that dropped what it was narrowed to would widen it on every save.
    [TestMethod]
    public async Task Changing_KeepsWhatItIsNarrowedTo()
    {
        // Given
        Open("change-webhook");
        RenderAsWriter(Webhook(
            environments: [new { Type = "environment", Id = Production, Name = "northwind/production" }],
            subjects: [new { Type = "component", Id = Payments, Name = "northwind/payments" }]));
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("input[type=url]")));

        // When
        await Press("Save");

        // Then
        var sent = Sent.OfType<UpdateGroupWebhookInput>().Single();
        Assert.AreSequenceEqual([Production], sent.EnvironmentIds.ToList());
        Assert.AreEqual("component", sent.SubjectIds.Single().Type);
        Assert.AreEqual(Payments, sent.SubjectIds.Single().Id);
    }

    // Why: a webhook somebody else adds, and what each row is sent, must show up without a refresh (ADR013).
    [TestMethod]
    public void TheTab_FollowsWebhooksArriving_AndEachRow()
    {
        var tab = RenderAsWriter(Webhook());

        tab.WaitForAssertion(() =>
        {
            Assert.Contains(ActivityKey.Type("webhook"), ActivityHub.Followed.ToList());
            Assert.Contains(ActivityKey.Entity(WebhookId), ActivityHub.Followed.ToList());
        });
    }
}
