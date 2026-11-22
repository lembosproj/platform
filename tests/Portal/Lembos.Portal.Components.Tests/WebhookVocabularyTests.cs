using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Organization.Groups.Webhooks;
using Lembos.Portal.Components.Platform.Credentials;

namespace Lembos.Portal.Components.Tests;

/// <summary>How a webhook's events and deliveries read on its group's Webhooks tab (ADR020).</summary>
[TestClass]
public class WebhookVocabularyTests
{
    internal static IReadOnlyList<IGetWebhookEventTypes_WebhookEventTypes> Catalog { get; } =
    [
        .. new[]
        {
            ("dev.lembos.workflow.group.awaiting-approval", "Workflows"),
            ("dev.lembos.workflow.group.succeeded", "Workflows"),
            ("dev.lembos.workflow.group.failed", "Workflows"),
            ("dev.lembos.check.failed", "Checks"),
            ("dev.lembos.check.recovered", "Checks")
        }.Select(entry => Stub.Of<IGetWebhookEventTypes_WebhookEventTypes>(new
        {
            Type = entry.Item1,
            Family = entry.Item2,
            Description = $"What {entry.Item1} means.",
            DataSchema = $"https://lembos.dev/schemas/events/{entry.Item1}.v1.json"
        }))
    ];

    // Why: a row naming every type it is sent would be a dozen chips that say less than "All workflow groups"; one
    // dropping a family it is sent part of would claim the webhook hears less than it does.
    [TestMethod]
    public void AWebhooksEvents_AreSaidByFamily_InTheCatalogsOrder()
    {
        // Given
        string[] chosen =
        [
            "dev.lembos.check.failed",
            "dev.lembos.workflow.group.failed", "dev.lembos.workflow.group.succeeded",
            "dev.lembos.workflow.group.awaiting-approval"
        ];

        // When
        var families = WebhookEvents.ByFamily(chosen, Catalog);

        // Then
        Assert.AreSequenceEqual(
            ["All workflow groups", "Checks: failed"],
            families.Select(family => family.Label).ToList());
    }

    [TestMethod]
    public void AFamilyChosenInPart_SaysHowMuch_WhereItsNamesWouldNotFitAChip()
    {
        var family = new WebhookFamilyChoice(WebhookFamilies.Workflows, 7, ["a", "b", "c"]);

        Assert.AreEqual("Workflow groups: 3 of 7", family.Label);
    }

    [TestMethod]
    public void AFamilyItIsSentNoneOf_IsLeftOut()
    {
        var families = WebhookEvents.ByFamily(["dev.lembos.check.recovered"], Catalog);

        Assert.AreSequenceEqual(["Checks: recovered"], families.Select(family => family.Label).ToList());
    }

    [TestMethod]
    public void AnEvent_IsSaidWithoutItsNamespaceOrFamily()
    {
        Assert.AreEqual("check.failed", WebhookEvents.Short("dev.lembos.check.failed"));
        Assert.AreEqual("recovered", WebhookEvents.Event("dev.lembos.check.recovered"));
    }

    // Why: every type of the Workflows family is about a group, so the family says so, and its events read without the
    // words every one of them repeats.
    [TestMethod]
    public void TheWorkflowsFamily_IsCalledWorkflowGroups_AndItsEventsSayWhatHappened()
    {
        var family = new WebhookFamilyChoice(
            WebhookFamilies.Workflows, 7,
            ["dev.lembos.workflow.group.awaiting-approval", "dev.lembos.workflow.group.rejected"]);

        Assert.AreEqual("Workflow groups: awaiting approval, rejected", family.Label);
        Assert.AreEqual("All workflow groups", (family with { Of = 2 }).Label);
        Assert.AreEqual("Checks", WebhookFamilies.Label(WebhookFamilies.Checks));
    }

    // Why: a delivery being retried has an answer from its endpoint worth reading; called "queued" it would read as
    // one nothing has tried yet.
    [TestMethod]
    public void APendingDeliveryThatWasTried_IsRetrying_NotQueued()
    {
        Assert.AreEqual("Retrying", WebhookDeliveryStatuses.Of(WebhookDeliveryStatuses.Pending, attempts: 2).Label);
        Assert.AreEqual("Queued", WebhookDeliveryStatuses.Of(WebhookDeliveryStatuses.Pending, attempts: 0).Label);
        Assert.AreEqual("Failed", WebhookDeliveryStatuses.Of(WebhookDeliveryStatuses.Failed, attempts: 5).Label);
    }

    // Why: the server refuses a signing key registered by hand — it is made with its webhook, which shows it once — so a
    // register sheet offering it would be a form whose every answer is a refusal.
    [TestMethod]
    public void ASigningKey_IsNeverOfferedForRegistering()
    {
        Assert.IsFalse(CredentialForm.Registrable.SelectMany(provider => provider.Types).Contains(CredentialForm.SigningKey));
        Assert.IsTrue(CredentialTypes.Of(CredentialForm.SigningKey).IsWebhookKey);
    }
}
