using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// "Created by" and "changed by" lead to the person, where there is a person and a page to lead to.
/// </summary>
[TestClass]
public class ActorLinkTests : PortalTestContext
{
    private static readonly Guid PersonId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000a1");

    private sealed record Actor(Guid Id, ActorType Type, string? Name) : IActorFields;

    private IRenderedComponent<ActorLink> Show(IActorFields? actor) =>
        Render<ActorLink>(parameters => parameters.Add(link => link.Actor, actor));

    [TestMethod]
    public void APerson_IsALinkToTheirPage()
    {
        Holding(PermissionNames.OrganizationUsersRead);

        var cut = Show(new Actor(PersonId, ActorType.User, "Ada Lovelace"));

        var link = cut.Find("a");
        Assert.AreEqual($"/organization/users/{PersonId}", link.GetAttribute("href"));
        Assert.AreEqual("Ada Lovelace", link.TextContent.Trim());
    }

    // Why: a link the reader may not follow is a click into a refusal; the name already answers "who".
    [TestMethod]
    public void APerson_IsJustAName_ToAReaderWhoCannotOpenUserPages()
    {
        Holding(PermissionNames.CatalogComponentsRead);

        var cut = Show(new Actor(PersonId, ActorType.User, "Ada Lovelace"));

        Assert.IsEmpty(cut.FindAll("a"));
        Assert.Contains("Ada Lovelace", cut.Markup);
    }

    // Why: most entries in a busy trail are written by machines, and "which one, and what else may it do" is
    // the question such an entry raises.
    [TestMethod]
    public void AServiceAccount_IsALinkToItsPage()
    {
        Holding(PermissionNames.OrganizationServiceAccountsRead);

        var cut = Show(new Actor(PersonId, ActorType.ServiceAccount, "Directory Synchronizer"));

        var link = cut.Find("a");
        Assert.AreEqual($"/organization/service-accounts/{PersonId}", link.GetAttribute("href"));
    }

    // Why: gated on the account kind's own permission, not on the user one — a Contributor reads people but
    // not machines, and a link they could not follow would be a click into a refusal.
    [TestMethod]
    public void AServiceAccount_IsJustAName_ToAReaderWhoCannotOpenServiceAccountPages()
    {
        Holding(PermissionNames.OrganizationUsersRead);

        var cut = Show(new Actor(PersonId, ActorType.ServiceAccount, "Directory Synchronizer"));

        Assert.IsEmpty(cut.FindAll("a"));
        Assert.Contains("Directory Synchronizer", cut.Markup);
    }

    [TestMethod]
    public void NoActor_IsThePlatform()
    {
        var cut = Show(null);

        Assert.IsEmpty(cut.FindAll("a"));
        Assert.Contains("The platform", cut.Markup);
    }
}
