using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Validation;

namespace Lembos.Orchestrator.Application.Tests.Validation;

/// <summary>A required id's refusal names the thing it refers to, as the Portal's field is labelled.</summary>
[TestClass]
public sealed class RequiredIdTests
{
    // Why: the Portal shows a refusal as it comes, under a field labelled "Owner". "'Owner Id' is required." named a field
    // the form does not have. The refusal stays keyed by the property, which is what binds it to that field.
    [TestMethod]
    public void AMissingOwner_IsRefusedByTheFieldsName_AndKeyedByItsProperty()
    {
        // Given
        var command = new CreateApiCommand("checkout/payments-api", Guid.Empty, "OPEN_API", "experimental");

        // When
        var refusal = new CreateApiCommandValidator().Validate(command).Errors.Single();

        // Then
        Assert.AreEqual("'Owner' is required.", refusal.ErrorMessage);
        Assert.AreEqual(nameof(CreateApiCommand.OwnerId), refusal.PropertyName);
    }

    // Why: this id is checked by a rule that several requests share, which is handed the property rather than naming it.
    [TestMethod]
    public void AMissingVersion_IsRefusedByItsName_FromASharedRule()
    {
        // Given
        var query = new GetInstanceSpecVersionDeparturesQuery(Guid.CreateVersion7(), Guid.Empty);

        // When
        var refusal = new GetInstanceSpecVersionDeparturesQueryValidator().Validate(query).Errors.Single();

        // Then
        Assert.AreEqual("'Version' is required.", refusal.ErrorMessage);
        Assert.AreEqual(nameof(GetInstanceSpecVersionDeparturesQuery.VersionId), refusal.PropertyName);
    }

    [TestMethod]
    [DataRow("OwnerId", "Owner")]
    [DataRow("SoftwareSystemId", "Software system")]
    [DataRow("BlueprintVersionId", "Blueprint version")]
    [DataRow("Id", "Id")]
    public void AnIdsName_IsItsWords_WithoutTheId(string property, string expected) =>
        Assert.AreEqual(expected, CommonRules.WithoutId(property));
}
