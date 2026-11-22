using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

[TestClass]
public class ServiceAccountVocabularyTests
{
    // Why: the platform's own principal holds no grants at all, so counting them would report the most
    // privileged principal on the platform as reaching nothing.
    [TestMethod]
    public void UnboundedReach_IsEverything_NotACountOfGrants()
    {
        Assert.AreEqual("Everything", ServiceAccountVocabulary.Reach(hasUnboundedReach: true, reachesWholeOrganization: false, scopeCount: 0));
    }

    // Why: "0 group subtrees" reads as a number to compare; "Nothing owned" says what it means.
    [TestMethod]
    public void NoGrants_ReachNothingOwned()
    {
        Assert.AreEqual("Nothing owned", ServiceAccountVocabulary.Reach(hasUnboundedReach: false, reachesWholeOrganization: false, scopeCount: 0));
        Assert.AreEqual("1 group subtree", ServiceAccountVocabulary.Reach(hasUnboundedReach: false, reachesWholeOrganization: false, scopeCount: 1));
        Assert.AreEqual("3 group subtrees", ServiceAccountVocabulary.Reach(hasUnboundedReach: false, reachesWholeOrganization: false, scopeCount: 3));
    }

    // Why: the Execution Agent reaches the whole organisation by default and may still hold subtree grants for
    // when it is narrowed; counting those would report it as reaching two groups when it reaches all of them.
    [TestMethod]
    public void WholeOrganization_IsNamed_NotACountOfGrants()
    {
        Assert.AreEqual(
            "Whole organisation",
            ServiceAccountVocabulary.Reach(hasUnboundedReach: false, reachesWholeOrganization: true, scopeCount: 2));
    }

    // Why: a declared account has no credential state worth a caption — its secret is configuration — and an
    // owned one whose secret was confirmed needs none either. A caption on either would read as a problem.
    [TestMethod]
    public void Credential_IsCaptionedOnlyWhileATeamsMachineWaitsForIdentity()
    {
        Assert.AreEqual("Credential pending", ServiceAccountVocabulary.Credential(isDeclared: false, awaitsProvisioning: true));
        Assert.IsNull(ServiceAccountVocabulary.Credential(isDeclared: false, awaitsProvisioning: false));
        Assert.IsNull(ServiceAccountVocabulary.Credential(isDeclared: true, awaitsProvisioning: true));
    }

    [TestMethod]
    public void Owner_IsThePlatformForADeclaredAccount()
    {
        Assert.AreEqual("The platform", ServiceAccountVocabulary.Owner(isDeclared: true, ownerGroupName: null));
        Assert.AreEqual("Checkout", ServiceAccountVocabulary.Owner(isDeclared: false, ownerGroupName: "Checkout"));
        Assert.AreEqual("A deleted group", ServiceAccountVocabulary.Owner(isDeclared: false, ownerGroupName: null));
    }

    [TestMethod]
    public void Acts_SaysWhetherAPersonMustBeBehindIt()
    {
        Assert.AreEqual("Only for a person", ServiceAccountVocabulary.Acts(requiresDelegation: true));
        Assert.AreEqual("On its own", ServiceAccountVocabulary.Acts(requiresDelegation: false));
    }
}
