using System.Security.Claims;
using Bunit;
using Lembos.Core.Activity;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Notifications;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The bell's count, as its badge and its label say it, and kept current as its person's inbox changes.</summary>
[TestClass]
public class NotificationBellTests : PortalTestContext
{
    private static readonly Guid Reader = Guid.CreateVersion7();

    private IRenderedComponent<NotificationBell> RenderWith(int unread)
    {
        Authorization.SetClaims(
            new Claim("sub", Reader.ToString()),
            new Claim(LembosClaims.Permission, PermissionNames.OrganizationNotificationsRead));
        Unread(unread);

        return Render<NotificationBell>();
    }

    private void Unread(int count) =>
        Answers[typeof(IGetUnreadNotificationCountResult)] =
            Stub.Of<IGetUnreadNotificationCountResult>(new { UnreadNotificationCount = count });

    private static EntityActivity InboxOf(Guid person) =>
        new(person, InboxActivity.Type, "changed", 0, DateTimeOffset.UtcNow);

    // Why: one stream per pod carries every bell on it; a bell opening its own was one held-open request per person
    // signed in (ADR019).
    [TestMethod]
    public void TheBell_FollowsEveryInbox_OnTheSharedStream()
    {
        var bell = RenderWith(1);

        bell.WaitForAssertion(() => Assert.Contains(ActivityKey.Type(InboxActivity.Type), ActivityHub.Followed.ToList()));
    }

    // Why: the stream carries everybody's inbox; a bell that re-read on any of them would ask the Orchestrator once for
    // every notification anybody on the pod got.
    [TestMethod]
    public void TheBell_ReReads_OnlyWhenItsOwnPersonsInboxChanges()
    {
        // Given
        var bell = RenderWith(1);
        bell.WaitForAssertion(() => Assert.Contains("Notifications, 1 unread", bell.Markup));
        Unread(4);

        // When
        ActivityHub.AnnounceToType(InboxOf(Guid.CreateVersion7()));

        // Then
        bell.WaitForAssertion(() => Assert.Contains("Notifications, 1 unread", bell.Markup));

        // When
        ActivityHub.AnnounceToType(InboxOf(Reader));

        // Then
        bell.WaitForAssertion(() => Assert.Contains("Notifications, 4 unread", bell.Markup));
    }

    // Why: the badge sits on the glyph's corner, room for one digit; a two-digit count spilled off the bell. The label
    // still says how many, so a screen reader is not told "five plus".
    [TestMethod]
    public void MoreThanFive_ReadsFivePlus_AndTheLabelSaysHowMany()
    {
        var bell = RenderWith(12);

        bell.WaitForAssertion(() =>
        {
            Assert.Contains("5+", bell.Markup);
            Assert.Contains("Notifications, 12 unread", bell.Markup);
        });
    }

    [TestMethod]
    public void FiveOrFewer_ReadsTheCount()
    {
        var bell = RenderWith(3);

        bell.WaitForAssertion(() => Assert.Contains(">3<", bell.Markup.Replace(" ", string.Empty)));
    }
}
