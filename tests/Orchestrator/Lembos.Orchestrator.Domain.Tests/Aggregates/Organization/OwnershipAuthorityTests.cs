using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

/// <summary>
/// The ownership layer of the three-layer authorization model. The scenario throughout
/// is this hierarchy:
/// <code>
/// engineering
///   └─ payments          owns component:checkout-api
///        └─ payments-core owns component:ledger
///   └─ logistics
/// </code>
/// Authority inherits <b>downward</b>: engineering reaches everything below it, payments
/// reaches payments-core's entities, and logistics reaches none of it.
/// </summary>
[TestClass]
public class OwnershipAuthorityTests
{
    private static readonly Guid Engineering = Guid.CreateVersion7();
    private static readonly Guid Payments = Guid.CreateVersion7();
    private static readonly Guid PaymentsCore = Guid.CreateVersion7();
    private static readonly Guid Logistics = Guid.CreateVersion7();

    // Ancestor chains as IGroupRepository.GetAncestorIdsAsync returns them:
    // nearest first, including the group itself.
    private static readonly Guid[] PaymentsChain = [Payments, Engineering];
    private static readonly Guid[] PaymentsCoreChain = [PaymentsCore, Payments, Engineering];
    private static readonly Guid[] EngineeringChain = [Engineering];

    // Why: the base case — a member of the owning group itself reaches the entity. If
    // this failed, ownership would grant nothing at all.
    [TestMethod]
    public void Reaches_WhenPrincipalIsInTheOwningGroup_ReturnsTrue()
    {
        // Given / When
        var reaches = OwnershipAuthority.Reaches([Payments], Payments, PaymentsChain);

        // Then
        Assert.IsTrue(reaches);
    }

    // Why: the decision the user made — authority inherits downward, so a member of
    // engineering can act on what payments owns. This is what makes the parent
    // hierarchy meaningful rather than merely descriptive.
    [TestMethod]
    public void Reaches_WhenPrincipalIsInAnAncestorGroup_ReturnsTrue()
    {
        // Given / When
        var directParent = OwnershipAuthority.Reaches([Engineering], Payments, PaymentsChain);
        var grandparent = OwnershipAuthority.Reaches([Engineering], PaymentsCore, PaymentsCoreChain);

        // Then
        Assert.IsTrue(directParent);
        Assert.IsTrue(grandparent);
    }

    // Why: inheritance is strictly downward. If it ran upward too, adding anyone to a
    // leaf team would silently grant them the whole organization — the escalation this
    // direction exists to prevent.
    [TestMethod]
    public void Reaches_WhenPrincipalIsInADescendantGroup_ReturnsFalse()
    {
        // Given / When
        var reaches = OwnershipAuthority.Reaches([PaymentsCore], Engineering, EngineeringChain);

        // Then
        Assert.IsFalse(reaches);
    }

    // Why: siblings share an ancestor but neither is above the other, so neither reaches
    // the other's entities. Intersecting against the owner's *ancestor* chain rather
    // than any shared ancestry is what produces this.
    [TestMethod]
    public void Reaches_WhenPrincipalIsInASiblingGroup_ReturnsFalse()
    {
        // Given / When
        var reaches = OwnershipAuthority.Reaches([Logistics], Payments, PaymentsChain);

        // Then
        Assert.IsFalse(reaches);
    }

    // Why: a principal belongs to several groups, and reach through any one of them is
    // enough. Requiring all of them would make multi-team membership subtractive.
    [TestMethod]
    public void Reaches_WhenAnyOneOfSeveralGroupsQualifies_ReturnsTrue()
    {
        // Given / When
        var reaches = OwnershipAuthority.Reaches([Logistics, Payments], Payments, PaymentsChain);

        // Then
        Assert.IsTrue(reaches);
    }

    // Why: a principal in no groups reaches nothing through ownership. They may still
    // hold a permission claim — that is the layer above — but ownership grants them
    // nothing, so this must not default to permissive.
    [TestMethod]
    public void Reaches_WithNoGroups_ReturnsFalse()
    {
        // Given / When
        var reaches = OwnershipAuthority.Reaches([], Payments, PaymentsChain);

        // Then
        Assert.IsFalse(reaches);
    }

    // Why: the chain has to include the owning group itself, or the base case above
    // would silently fail — a caller who built the chain of *strict* ancestors would
    // lock the owner out of their own entity. Asserting it turns that into a loud error
    // rather than a mysterious denial.
    [TestMethod]
    public void Reaches_WhenChainOmitsTheOwningGroup_Throws()
    {
        // Given — a chain of strict ancestors, missing Payments itself
        Guid[] strictAncestorsOnly = [Engineering];

        // When
        var evaluate = () => { _ = OwnershipAuthority.Reaches([Payments], Payments, strictAncestorsOnly); };

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(evaluate);
    }

    [TestMethod]
    public void Reaches_WithEmptyOwnerGroupId_Throws()
    {
        // Given / When
        var evaluate = () => { _ = OwnershipAuthority.Reaches([Payments], Guid.Empty, PaymentsChain); };

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(evaluate);
    }

    [TestMethod]
    public void Reaches_WithNullArguments_Throws()
    {
        // Given / When
        var nullPrincipals = () => { _ = OwnershipAuthority.Reaches(null!, Payments, PaymentsChain); };
        var nullChain = () => { _ = OwnershipAuthority.Reaches([Payments], Payments, null!); };

        // Then
        Assert.ThrowsExactly<ArgumentNullException>(nullPrincipals);
        Assert.ThrowsExactly<ArgumentNullException>(nullChain);
    }

    // ── EnsureReaches ──

    [TestMethod]
    public void EnsureReaches_WhenReachable_DoesNotThrow()
    {
        // Given / When
        OwnershipAuthority.EnsureReaches([Engineering], Payments, PaymentsChain, "component:checkout-api");

        // Then — reaching this line without throwing is the assertion
    }

    // Why: the message has to name the entity, because a command handler's denial
    // surfaces to a developer who needs to know which of several entities in the request
    // they lacked reach over.
    [TestMethod]
    public void EnsureReaches_WhenNotReachable_ThrowsNamingTheEntity()
    {
        // Given / When
        var ensure = () => OwnershipAuthority.EnsureReaches(
            [Logistics], Payments, PaymentsChain, "component:checkout-api");

        // Then
        var exception = Assert.ThrowsExactly<OrchestratorDomainException>(ensure);
        Assert.Contains("component:checkout-api", exception.Message);
    }
}
