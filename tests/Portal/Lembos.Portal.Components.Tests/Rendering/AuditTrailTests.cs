using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// An entity's Audit tab as a reader reads it: each entry's own sentence, what the platform keeps, and the entries
/// that predate sentences (ADR003).
/// </summary>
[TestClass]
public class AuditTrailTests : PortalTestContext
{
    private static object Entry(string eventName, string? description) => new
    {
        Id = Guid.CreateVersion7(),
        EventName = eventName,
        Description = description,
        EntityType = "component",
        EntityId = Guid.CreateVersion7(),
        Timestamp = DateTimeOffset.UtcNow,
        Payload = """{"OldName":"default/payments","NewName":"default/payments-gateway"}"""
    };

    private IRenderedComponent<AuditTrail> Render(string? notice, params object[] entries)
    {
        Holding(PermissionNames.GovernanceAuditLogRead);

        Answers[typeof(IListAuditLogResult)] = Stub.Of<IListAuditLogResult>(new
        {
            AuditLog = Stub.For<IListAuditLogResult>(nameof(IListAuditLogResult.AuditLog), new
            {
                TotalCount = entries.Length,
                Nodes = Stub.ListFor<IListAuditLog_AuditLog>(nameof(IListAuditLog_AuditLog.Nodes), entries)
            })
        });
        Answers[typeof(IGetAuditRetentionResult)] = Stub.Of<IGetAuditRetentionResult>(new
        {
            AuditRetention = Stub.For<IGetAuditRetentionResult>("AuditRetention", new
            {
                Notice = notice,
                Since = notice is null ? (DateTimeOffset?)null : DateTimeOffset.UtcNow.AddDays(-365)
            })
        });

        return Render<AuditTrail>(parameters => parameters.Add(trail => trail.EntityId, Guid.CreateVersion7()));
    }

    // Why: the point of the change. A row that reads "Component renamed" makes the reader open the payload to learn
    // from what to what; the server's sentence says it, and the page must show it rather than word one of its own.
    [TestMethod]
    public void AnEntry_ReadsAsItsOwnSentence_WithItsEventBesideIt()
    {
        var trail = Render(null, Entry("catalog-entity-renamed", "Renamed from payments to payments-gateway"));

        trail.WaitForAssertion(() =>
        {
            Assert.Contains("Renamed from payments to payments-gateway", trail.Markup);
            Assert.Contains("Catalog entity renamed", trail.Markup);
        });
    }

    // Why: a change an agent made for somebody reads as their own unless the row names both (ADR003).
    [TestMethod]
    public void AChangeMadeForSomebody_NamesThem_AndTheAccountThatMadeIt()
    {
        var trail = Render(null, new
        {
            Id = Guid.CreateVersion7(),
            EventName = "component-archived",
            Description = "Archived",
            EntityType = "component",
            EntityId = Guid.CreateVersion7(),
            Timestamp = DateTimeOffset.UtcNow,
            Actor = Stub.Of<IListAuditLog_AuditLog_Nodes_Actor>(
                new { Id = Guid.CreateVersion7(), Type = ActorType.User, Name = "Ana" }),
            ActingAccount = Stub.Of<IListAuditLog_AuditLog_Nodes_ActingAccount>(
                new { Id = Guid.CreateVersion7(), Type = ActorType.ServiceAccount, Name = "AI Agent Runner" })
        });

        trail.WaitForAssertion(() => StringAssert.Matches(
            trail.Find("td[data-label='Actor']").TextContent, new(@"Ana\s*through\s+AI Agent Runner")));
    }

    // Why: the page renders what is kept rather than knowing the setting; worded in one place, the audit page and
    // every Audit tab cannot disagree about it. Said behind the head's (i), as every list's explanation is.
    [TestMethod]
    public void WhatIsKept_IsSaidInTheServersWords_AndOnlyWhereSomethingIsRemoved()
    {
        var popovers = Render<MudPopoverProvider>();
        var kept = Render("Entries older than 365 days are removed", Entry("component-created", "Created as payments"));

        kept.WaitForAssertion(() => kept.Find(NoteButton).Click());
        popovers.WaitForAssertion(() => Assert.Contains("Entries older than 365 days are removed.", popovers.Markup));
    }

    [TestMethod]
    public void WhereEverythingIsKept_ThereIsNothingToSay()
    {
        var everything = Render(null, Entry("component-created", "Created as payments"));

        everything.WaitForAssertion(() => Assert.Contains("Created as payments", everything.Markup));
        Assert.IsEmpty(everything.FindAll(NoteButton));
    }

    // Why: an entry written before sentences were kept has none, and inventing one would be evidence nobody wrote.
    // The list says so once — not on every row, and not at all where every row has one.
    [TestMethod]
    public void EntriesFromBeforeDescriptions_AreSaidToBeSoOnce()
    {
        var popovers = Render<MudPopoverProvider>();
        var older = Render(null, Entry("component-created", null), Entry("component-renamed", null),
            Entry("component-archived", "Archived"));

        older.WaitForAssertion(() => older.Find(NoteButton).Click());
        popovers.WaitForAssertion(() => Assert.Contains("Entries recorded before descriptions were kept", popovers.Markup));
    }

    [TestMethod]
    public void WhereEveryEntryHasItsSentence_ThereIsNothingToSay()
    {
        var current = Render(null, Entry("component-archived", "Archived"));

        current.WaitForAssertion(() => Assert.Contains("Archived", current.Markup));
        Assert.IsEmpty(current.FindAll(NoteButton));
    }

    private const string NoteButton = "button[aria-label='About Audit entries']";
}
