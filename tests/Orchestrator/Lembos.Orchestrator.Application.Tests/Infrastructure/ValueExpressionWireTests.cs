using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>A value's expression on the wire: read as a case with its written form, and sent as one member per case.</summary>
[TestClass]
public sealed class ValueExpressionWireTests
{
    // Why: a reference is stored in parts and shown as its author wrote it. The Portal shows this text as it is, so read
    // back in parts an author could not tell which dependency and output a value names.
    [TestMethod]
    public void AReference_IsReadAsWritten_WithItsParts()
    {
        // Given
        var entry = EntityRef.To("resource", Guid.CreateVersion7());

        // When
        var model = ValueExpressionProjection.Model(new ReferenceExpression(ValueReference.ToDependency(entry, "connection_string")));

        // Then
        Assert.AreEqual($"from:{entry}:connection_string", model.Written);
        var dependency = Assert.IsInstanceOfType<DependencyReferenceModel>(
            Assert.IsInstanceOfType<ReferenceExpressionModel>(model).Reference);
        Assert.AreEqual(entry.Id, dependency.EntryId);
        Assert.AreEqual("connection_string", dependency.Output);
    }

    // Why: what an author sends is the case they chose. A member read as another case — a template sent and a literal
    // stored — would change how the value resolves with nothing to say so.
    [TestMethod]
    public void EachMemberSent_IsReadAsItsOwnCase()
    {
        // Given
        var entry = Guid.CreateVersion7();
        InputValueInput[] sent =
        [
            new("replicas", new ValueExpressionInput(Literal: "3")),
            new("tier", new ValueExpressionInput(Reference: new ValueReferenceInput(EnvironmentOutput: "tier"))),
            new("tag", new ValueExpressionInput(Reference: new ValueReferenceInput(Artifact: "tag"))),
            new("stage", new ValueExpressionInput(Reference: new ValueReferenceInput(Context: "environment.stage"))),
            new("dsn", new ValueExpressionInput(Reference: new ValueReferenceInput(
                Dependency: new DependencyReferenceInput("resource", entry, "connection_string")))),
            new("host", new ValueExpressionInput(Template: "{{ component.name }}.example.com")),
            new("dimensions", new ValueExpressionInput(Derivation: "slotDimensions")),
            new("database", new ValueExpressionInput(Secret: new SecretReferenceDto("kv/db", "password")))
        ];

        // When
        var read = sent.Select(ValueExpressionMapping.ToInputValue).Select(value => value.Expression).ToList();

        // Then
        Assert.AreSequenceEqual(
            [
                new LiteralExpression("3"),
                new ReferenceExpression(new EnvironmentOutputReference("tier")),
                new ReferenceExpression(new ArtifactReference("tag")),
                new ReferenceExpression(new ContextReference("environment.stage")),
                new ReferenceExpression(ValueReference.ToDependency(EntityRef.To("resource", entry), "connection_string")),
                new TemplateExpression("{{ component.name }}.example.com"),
                new DerivationExpression("slotDimensions"),
                new SecretExpression(new SecretReference("kv/db", "password", null))
            ],
            read);
    }

    // Why: a name sent under another scope's member reads a different thing than the author picked. Accepted, the
    // Portal's split of a written reference by its root would be the only check, and it could be wrong unseen.
    [TestMethod]
    public void ANameUnderAnotherScopesMember_IsRefused_SayingWhereItBelongs()
    {
        // Given
        var sent = new InputValueInput("tag", new ValueExpressionInput(Reference: new ValueReferenceInput(Context: "artifact.tag")));

        // When
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(() => ValueExpressionMapping.ToInputValue(sent));

        // Then
        Assert.Contains("Send it under artifact", refusal.Message);
    }

    // Why: the schema says one member with @oneOf, but a caller that is not GraphQL meets only the mapping. Two members
    // taken as either would store a value the author did not choose.
    [TestMethod]
    public void TwoMembersSent_AreRefused()
    {
        // Given
        var sent = new InputValueInput("replicas", new ValueExpressionInput(Literal: "3", Template: "{{ environment.name }}"));

        // When
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(() => ValueExpressionMapping.ToInputValue(sent));

        // Then
        Assert.StartsWith("'replicas' is said one way", refusal.Message);
    }

    // Why: an output is read from what its own level was given or installed as. A chart's output reading another entry's
    // dependency, or an input value reading values.*, would resolve to nothing wherever it ran, with nothing to say why.
    [TestMethod]
    public void AnOutputReadsTheOutputVocabulary_AndAnInputValueDoesNot()
    {
        // Given
        var release = new OutputSourceInput(Reference: new ValueReferenceInput(Context: "release.namespace"));
        var values = new OutputSourceInput(Reference: new ValueReferenceInput(ResolvedInput: "ingress.host"));
        var dependency = new OutputSourceInput(Reference: new ValueReferenceInput(
            Dependency: new DependencyReferenceInput("resource", Guid.CreateVersion7(), "endpoint")));
        var inputValue = new InputValueInput("host", new ValueExpressionInput(
            Reference: new ValueReferenceInput(ResolvedInput: "ingress.host")));

        // When / Then
        Assert.AreEqual(new ReferenceOutput(new ContextReference("release.namespace")), OutputSourceMapping.ToSource("ns", release));
        Assert.AreEqual(new ReferenceOutput(new ResolvedInputReference("ingress.host")), OutputSourceMapping.ToSource("host", values));
        Assert.Contains(
            "an output is read from what its own level was given",
            Assert.ThrowsExactly<OrchestratorDomainException>(() => OutputSourceMapping.ToSource("db", dependency)).Message);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ValueExpressionMapping.ToInputValue(inputValue));
    }

    // Why: an extract is sent as its object and field. Read as another source, or with its path left as text, the Worker
    // would read nothing, or another field.
    [TestMethod]
    public void AnExtractSent_IsReadAsItsObjectAndField()
    {
        // Given
        var sent = new OutputSourceInput(Extract: new ExtractOutputInput(
            "networking.k8s.io/v1", "Ingress", "{{ release.name }}", "status.loadBalancer.ingress[0].hostname"));

        // When
        var source = OutputSourceMapping.ToSource("address", sent);

        // Then
        Assert.AreEqual(
            new ExtractOutput("networking.k8s.io/v1", "Ingress", "{{ release.name }}", ".status.loadBalancer.ingress[0].hostname"),
            source);
    }
}
