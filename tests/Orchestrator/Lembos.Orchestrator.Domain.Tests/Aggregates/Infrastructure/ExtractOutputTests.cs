using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>An output read from an object a chart installed: its object, its field, and what it may never read.</summary>
[TestClass]
public class ExtractOutputTests
{
    // Why: the Worker walks the path it is sent and never reads the text. A path read loosely — a wildcard taken as a
    // name, a quoted name split at its dots — would walk to another field, or to none, with nothing to say why.
    [TestMethod]
    [DataRow(".status.loadBalancer.ingress[0].hostname", ".status.loadBalancer.ingress[0].hostname")]
    [DataRow("status.loadBalancer.ingress[0].hostname", ".status.loadBalancer.ingress[0].hostname")]
    [DataRow("$.spec.clusterIP", ".spec.clusterIP")]
    [DataRow(".metadata.annotations['kubernetes.io/ingress.class']", ".metadata.annotations['kubernetes.io/ingress.class']")]
    public void APlainPath_IsReadAsItsSteps_AndWrittenBackTheSameWay(string written, string canonical)
    {
        // Given / When
        var path = ObjectPath.Parse(written);

        // Then
        Assert.AreEqual(canonical, path.ToString());
        Assert.AreEqual(path, ObjectPath.Parse(path.ToString()));
    }

    // Why: a wildcard or a filter makes a path an expression that matches several fields or none, depending on the
    // object. Accepted, an output's value would change with the object's shape rather than with what the author named.
    [TestMethod]
    [DataRow(".status.loadBalancer.ingress[*].hostname")]
    [DataRow(".status.conditions[?(@.type=='Ready')].status")]
    [DataRow("..hostname")]
    [DataRow("")]
    public void AWildcardAFilterOrNothing_IsRefused(string written) =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ObjectPath.Parse(written));

    // Why: a Secret's values would land in a deployment's record and every consumer's inputs. A secret output hands out
    // where the secret is instead, so an extract never reads one.
    [TestMethod]
    public void ASecret_IsNeverRead()
    {
        // Given / When
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(
            () => new ExtractOutput("v1", "Secret", "{{ release.name }}-db", ".data.password"));

        // Then
        Assert.Contains("secret output", refusal.Message);
    }

    // Why: the object's name is resolved before the Worker reads it. A name reading something the output vocabulary does
    // not hold would leave the output unread at every deploy, and an API version or kind miswritten would find no object.
    [TestMethod]
    public void TheObject_IsCheckedWhenWritten()
    {
        // Given / When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ExtractOutput("networking.k8s.io/beta", "Ingress", "web", ".spec"));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ExtractOutput("v1", "service", "web", ".spec"));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ExtractOutput("v1", "Service", "{{ nowhere.name }}", ".spec"));

        var read = new ExtractOutput("networking.k8s.io/v1", "Ingress", "{{ release.name }}", "status.loadBalancer.ingress[0].hostname");
        Assert.AreEqual(".status.loadBalancer.ingress[0].hostname", read.Path);
        Assert.IsFalse(read.Sensitive);
        Assert.IsTrue(read.IsReadAfterApply);
    }
}
