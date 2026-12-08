using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;
using Lembos.Portal.Components.Shared;
using GoPage = Lembos.Portal.Components.Notifications.Go;
using NotificationsPage = Lembos.Portal.Components.Notifications.Index;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The inbox page as its reader reads it: each row opening where it is answered, unread ones marked (ADR019).</summary>
[TestClass]
public class NotificationsPageTests : PortalTestContext
{
    private static readonly Guid CredentialId = Guid.CreateVersion7();
    private static readonly Guid EntryId = Guid.CreateVersion7();
    private static readonly Guid EnvironmentId = Guid.CreateVersion7();
    private static readonly Guid WorkflowId = Guid.CreateVersion7();

    private static object Entry(bool read, string? settlement = null) => new
    {
        Id = EntryId,
        Topic = "CheckFailed",
        Title = "platform/github fails its check",
        Summary = "Source access check: Unauthorized",
        RaisedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
        ReadAt = read ? DateTimeOffset.UtcNow : (DateTimeOffset?)null,
        SettledAt = settlement is null ? (DateTimeOffset?)null : DateTimeOffset.UtcNow,
        Settlement = settlement,
        Opens = Stub.For<INotificationFields>("Opens", new
        {
            Type = "credential",
            Id = CredentialId,
            Name = "platform/github",
            Slot = (string?)null,
            RunId = (Guid?)null,
            ReleaseId = (Guid?)null,
            Version = (string?)null
        })
    };

    /// <summary>
    /// A step group of an apply waits for the reader's approval: the notification names its workflow.
    /// </summary>
    private static object ApprovalOfAWorkflow() => new
    {
        Id = EntryId,
        Topic = "PlanApprovalNeeded",
        Title = "Approve the plan for northwind/prod · eu-west",
        Summary = "Waiting for 1 approver holding automation:workflows:approve.",
        RaisedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
        ReadAt = (DateTimeOffset?)null,
        SettledAt = (DateTimeOffset?)null,
        Settlement = (string?)null,
        Opens = Stub.For<INotificationFields>("Opens", new
        {
            Type = "environment",
            Id = EnvironmentId,
            Name = "northwind/prod",
            Slot = (string?)"eu-west",
            RunId = (Guid?)null,
            ReleaseId = (Guid?)null,
            Version = (string?)null,
            WorkflowId = (Guid?)WorkflowId
        })
    };

    private IRenderedComponent<NotificationsPage> Render(params object[] entries)
    {
        Holding(PermissionNames.OrganizationNotificationsRead);

        Answers[typeof(IListNotificationsResult)] = Stub.Of<IListNotificationsResult>(new
        {
            NotificationsConnection = Stub.For<IListNotificationsResult>(nameof(IListNotificationsResult.NotificationsConnection), new
            {
                TotalCount = entries.Length,
                Nodes = Stub.ListFor<IListNotifications_NotificationsConnection>(nameof(IListNotifications_NotificationsConnection.Nodes), entries)
            })
        });
        Answers[typeof(IGetUnreadNotificationCountResult)] = Stub.Of<IGetUnreadNotificationCountResult>(new
        {
            UnreadNotificationCount = entries.Length
        });
        // Opening an unread one marks it read; the payload answers how many are left unread.
        Answers[typeof(IMarkNotificationsReadResult)] = Stub.Of<IMarkNotificationsReadResult>(new
        {
            MarkNotificationsRead = Stub.For<IMarkNotificationsReadResult>("MarkNotificationsRead", new { Unread = (int?)0 })
        });

        return Render<NotificationsPage>();
    }

    // Why: a row opens its details first, which say how it stands — an approval somebody else already gave needs no
    // trip to the run — and an unread one has to stand out, the list's whole job.
    [TestMethod]
    public void AnUnreadRow_OpensItsDetails_AndStandsOut()
    {
        var page = Render(Entry(read: false));

        page.WaitForAssertion(() =>
        {
            Assert.Contains($"open={EntryId}", page.Markup);
            Assert.Contains("inbox-row-unread", page.Markup);
        });
    }

    // Why: the details are the way on to the decision, and opening them is reading them — the bell has to move.
    [TestMethod]
    public void TheOneOpen_LeadsOnToWhereItIsAnswered_AndIsMarkedRead()
    {
        Navigation.NavigateTo($"/notifications?open={EntryId}");

        var page = Render(Entry(read: false));

        page.WaitForAssertion(() =>
        {
            Assert.Contains($"href=\"{EntityTypes.Credentials.HrefFor(CredentialId)}\"", page.Markup);
            Assert.Contains("Open platform/github", page.Markup);
            Assert.IsTrue(Sent.OfType<IEnumerable<Guid>>().Any(ids => ids.Contains(EntryId)));
        });
    }

    // Why: a step group's approval names its workflow, not a run. The way on must open the workflow on its environment's
    // Activity tab, where the details open the group whose approval waits.
    [TestMethod]
    public void AnApprovalOfAWorkflow_LeadsOnToTheWorkflow()
    {
        Navigation.NavigateTo($"/notifications?open={EntryId}");

        var page = Render(ApprovalOfAWorkflow());

        page.WaitForAssertion(() => Assert.AreEqual(
            EnvironmentLinks.Workflow(EnvironmentId, WorkflowId),
            page.FindAll("a").Single(link => link.TextContent.Contains("Open the workflow")).GetAttribute("href")));
    }

    // Why: a webhook's link and a group's email name the page by ids. A link that names a workflow must open the
    // workflow on its subject's Activity.
    [TestMethod]
    public void AGoLinkThatNamesAWorkflow_OpensTheWorkflow()
    {
        Navigation.NavigateTo($"/go?type=environment&id={EnvironmentId}&slot=eu-west&workflow={WorkflowId}");

        Render<GoPage>();

        Assert.AreEqual(EnvironmentLinks.Workflow(EnvironmentId, WorkflowId), new Uri(Navigation.Uri).PathAndQuery);
    }

    // Why: an approval somebody else gave should say so, not vanish — the reader away for a day still learns of it.
    [TestMethod]
    public void ASettledRow_SaysHowItEnded()
    {
        var page = Render(Entry(read: true, settlement: "Recovered"));

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Recovered", page.Markup);
            Assert.DoesNotContain("inbox-row-unread", page.Markup);
        });
    }

    // Why: the filter is in the address, so a link to "my unread" opens exactly that — and asks the server for it
    // rather than hiding rows it fetched.
    [TestMethod]
    public void UnreadInTheAddress_AsksTheServerForUnreadOnly()
    {
        Navigation.NavigateTo("/notifications?show=unread");

        var page = Render(Entry(read: false));

        page.WaitForAssertion(() => Assert.Contains(true, Sent.OfType<bool>().ToList()));
    }

    [TestMethod]
    public void AnEmptyInbox_SaysWhatWouldAppearThere()
    {
        var page = Render();

        page.WaitForAssertion(() => Assert.Contains("waits for your approval", page.Markup));
    }
}
