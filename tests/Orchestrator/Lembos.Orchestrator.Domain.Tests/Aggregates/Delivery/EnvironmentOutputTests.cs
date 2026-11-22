using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// The shared vocabulary an environment version publishes as <c>environment.outputs.*</c>, and what
/// makes it shareable.
/// </summary>
/// <remarks>
/// This is the half of the design that turns N blueprints × M environments into N + M. A blueprint
/// referencing a name defined once here costs every environment nothing; a blueprint demanding a
/// parameter of every environment costs each of them an edit by someone who has never heard of it.
/// </remarks>
[TestClass]
public class EnvironmentOutputTests
{
    private static EnvironmentVersion Version(params EnvironmentOutput[] outputs) =>
        new(Guid.CreateVersion7(), "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())), null, false,
            null, outputs, null, null, null);

    [TestMethod]
    public void AVersion_PublishesTheNamesItDeclares()
    {
        // Given / When
        var version = Version(
            new EnvironmentOutput("baseDomain", "\"eu.example.com\""),
            new EnvironmentOutput("dbTier", "\"db.t4g.small\""));

        // Then — in name order, because this is one side of a set comparison
        Assert.AreSequenceEqual(
            ["baseDomain", "dbTier"], [.. version.DeclaredOutputNames]);
        Assert.AreEqual("\"db.t4g.small\"", version.FindOutput("dbTier")!.Json);
    }

    // Why: JSON rather than a string, so an environment can publish a boolean feature flag or a
    // list of permitted regions without either being spelled as text somebody has to parse.
    [TestMethod]
    public void AnOutput_NeedNotBeAString()
    {
        // Given / When
        var version = Version(new EnvironmentOutput("multiAz", "true"));

        // Then
        Assert.AreEqual("true", version.FindOutput("multiAz")!.Json);
    }

    // Why: `environment.outputs.` takes a single key rather than a path, so a dotted name could be
    // declared here and never referenced — a definition nothing can read is worse than a refusal.
    [TestMethod]
    public void ADottedName_IsRefused()
    {
        // Given / When
        var create = () => new EnvironmentOutput("db.tier", "\"small\"");

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(create);
        Assert.Contains("single key", error.Message);
    }

    [TestMethod]
    public void AValueThatIsNotJson_IsRefused()
    {
        // Given / When
        var create = () => new EnvironmentOutput("baseDomain", "eu.example.com");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(create);
    }

    // Why: two declarations for one name is ambiguous in a way no resolution order fixes, and every
    // blueprint reading that name would get whichever happened to win.
    [TestMethod]
    public void TwoOutputsForOneName_AreRefused()
    {
        // Given / When
        var create = () => Version(
            new EnvironmentOutput("dbTier", "\"small\""),
            new EnvironmentOutput("dbTier", "\"large\""));

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(create);
        Assert.Contains("A name has one value", error.Message);
    }

    // Why: a payment provider that differs per country is an override, not a reason to fork the
    // environment. The slot's answer has to win over the version's for the same name, or the
    // override would be unreadable.
    [TestMethod]
    public void ASlotOverride_WinsOverTheVersionDeclaration()
    {
        // Given
        var version = new EnvironmentVersion(
            Guid.CreateVersion7(), "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())), null, false,
            [
                new SlotDefinition("de", [SlotDimension.Of("country", "DE")],
                    [new EnvironmentOutput("paymentProvider", "\"sepa\"")]),
                new SlotDefinition("us", [SlotDimension.Of("country", "US")], null)
            ],
            [new EnvironmentOutput("paymentProvider", "\"card\"")],
            null, null, null);

        // Then
        Assert.AreEqual("\"sepa\"", version.FindOutput("paymentProvider", "de")!.Json);
        Assert.AreEqual("\"card\"", version.FindOutput("paymentProvider", "us")!.Json);
        Assert.AreEqual("\"card\"", version.FindOutput("paymentProvider")!.Json);
    }

    // Why: an override for a name the version never declared is still a legitimate publication —
    // the slot is the only place that fact exists — so it must resolve rather than be ignored.
    [TestMethod]
    public void ASlotMayPublishANameTheVersionDoesNot()
    {
        // Given
        var version = new EnvironmentVersion(
            Guid.CreateVersion7(), "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())), null, false,
            [
                new SlotDefinition("de", [SlotDimension.Of("country", "DE")],
                    [new EnvironmentOutput("dataResidency", "\"eu\"")])
            ],
            null, null, null, null);

        // Then
        Assert.AreEqual("\"eu\"", version.FindOutput("dataResidency", "de")!.Json);
        Assert.IsNull(version.FindOutput("dataResidency"));
    }

    [TestMethod]
    public void TwoOverridesForOneNameOnOneSlot_AreRefused()
    {
        // Given / When
        var create = () => new SlotDefinition("de", null,
            [
                new EnvironmentOutput("dbTier", "\"small\""),
                new EnvironmentOutput("dbTier", "\"large\"")
            ]);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(create);
        Assert.Contains("A name has one value", error.Message);
    }

    // Why: the content hash decides whether republishing changed anything, and a version that
    // redeclared a shared value while keeping everything else identical has certainly changed
    // something.
    [TestMethod]
    public void ChangingADeclaredOutput_ChangesTheContentHash()
    {
        // Given
        var before = Version(new EnvironmentOutput("dbTier", "\"small\""));
        var after = Version(new EnvironmentOutput("dbTier", "\"large\""));

        // Then
        Assert.AreNotEqual(before.ContentHash, after.ContentHash);
    }

    // Why: an environment that publishes no shared vocabulary is complete, not incomplete — the
    // blueprints that run on it simply take their values from elsewhere.
    [TestMethod]
    public void AVersionWithNoDeclaredOutputs_IsValid()
    {
        // Given / When
        var version = Version();

        // Then
        Assert.IsEmpty(version.DeclaredOutputs);
        Assert.IsEmpty(version.DeclaredOutputNames);
    }
}
