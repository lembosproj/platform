using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Organization.Groups.Webhooks;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The webhooks an environment's, a component's or a resource's events reach, as its page lists them (ADR020).
/// </summary>
[TestClass]
public class EntityWebhooksTests : PortalTestContext
{
    private static readonly Guid ComponentId = Guid.CreateVersion7();
    private static readonly Guid GroupId = Guid.CreateVersion7();

    private IRenderedComponent<EntityWebhooks> Render(params object[] webhooks)
    {
        Holding(PermissionNames.OrganizationGroupsRead);

        Answers[typeof(IGetWebhooksForResult)] = Stub.Of<IGetWebhooksForResult>(new
        {
            WebhooksFor = Stub.ListFor<IGetWebhooksForResult>("WebhooksFor", webhooks),
            WebhookEventTypes = Stub.ListFor<IGetWebhooksForResult>(
                "WebhookEventTypes",
                [.. WebhookVocabularyTests.Catalog.Select(entry => (object)new { entry.Type, entry.Family })])
        });

        return Render<EntityWebhooks>(parameters => parameters
            .Add(card => card.Of, EntityTypes.Components)
            .Add(card => card.Id, ComponentId));
    }

    // Why: whoever changes a component should see who is told of it, and get to where that is changed in one click.
    [TestMethod]
    public void AWebhookReachingIt_IsATile_LeadingToItsGroupsWebhooksTab()
    {
        var card = Render(new
        {
            Id = Guid.CreateVersion7(),
            Name = "Incident bot",
            GroupId,
            GroupName = "Runtime Squad",
            EventTypes = new[] { "dev.lembos.workflow.group.failed" }
        });

        card.WaitForAssertion(() =>
        {
            Assert.Contains("Incident bot", card.Markup);
            Assert.Contains("Runtime Squad", card.Markup);
            Assert.Contains("Workflow groups: failed", card.Markup);
            Assert.Contains($"{EntityTypes.Groups.HrefFor(GroupId)}?tab={TabKeys.Webhooks}", card.Markup);
        });
        Assert.Contains("component", Sent.OfType<string>().ToList());
    }

    // Why: most entities have no webhook; a card saying so on every page would be noise.
    [TestMethod]
    public void NoWebhookReachingIt_DrawsNothing()
    {
        var card = Render();

        card.WaitForAssertion(() => Assert.Contains("component", Sent.OfType<string>().ToList()));
        Assert.AreEqual(string.Empty, card.Markup.Trim());
    }
}
