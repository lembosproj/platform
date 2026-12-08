using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using StrawberryShake;

namespace Lembos.Portal.Components.Tests;

[TestClass]
public class MutationOutcomeTests
{
    // Why: a mutation's refusal comes in its payload, not as a GraphQL error (ADR009). A form that read only GraphQL
    // errors would close as if the change were made, and the reader would never see which field to fix.
    [TestMethod]
    public void ARefusalInThePayload_IsRefused_WithTheCodeAndFieldsAFormShows()
    {
        // Given
        var refused = Result(Stub.ListFor<IPayloadErrors>(
            "Errors",
            new Stub.Shaped(typeof(IValidationErrorFields), new
            {
                __typename = "ValidationError",
                Message = "One or more validation errors occurred.",
                FieldErrors = Stub.ListFor<IValidationErrorFields>(
                    "FieldErrors", new { Field = "Name", Messages = new[] { "Name is required." } })
            })));

        // When
        var outcome = MutationOutcome.From(refused, data => data.CreateApi);

        // Then
        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual("VALIDATION", outcome.Code);
        Assert.AreEqual("Name is required.", outcome.FieldErrors.First("name"));
    }

    // Why: the payload's errors are empty on success; reading an empty list as a refusal would fail every change.
    [TestMethod]
    public void APayloadWithNoErrors_Succeeded()
    {
        // Given
        var done = Result(Stub.ListFor<IPayloadErrors>("Errors"));

        // When
        var outcome = MutationOutcome.From(done, data => data.CreateApi);

        // Then
        Assert.IsTrue(outcome.Succeeded);
    }

    private static IOperationResult<ICreateApiResult> Result(Array errors) =>
        Stub.Of<IOperationResult<ICreateApiResult>>(new
        {
            Data = Stub.Of<ICreateApiResult>(new
            {
                CreateApi = Stub.For<ICreateApiResult>("CreateApi", new { Errors = errors })
            }),
            Errors = Array.Empty<IClientError>()
        });
}
