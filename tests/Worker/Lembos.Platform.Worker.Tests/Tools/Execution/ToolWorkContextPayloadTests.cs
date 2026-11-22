using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Helm.Workflows;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;
using Lembos.ServiceDefaults.Temporal;
using Temporalio.Converters;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// That what a tool's work is prepared with can actually be sent.
/// </summary>
/// <remarks>
/// <b>Written because nothing else looks.</b> An activity's arguments and its return value cross a process boundary as
/// Temporal payloads, which are JSON — so a type the compiler accepts and every other test constructs happily can still
/// be impossible to send, and the failure appears only at runtime, in a worker, as an activity that fails and retries
/// until it gives up. A record of steps keyed by a tuple did exactly that once: System.Text.Json refuses a ValueTuple
/// as a dictionary key, and the build was clean.
/// <para>
/// Round-tripped rather than merely serialized, because writing is only half of it: the far side has to read back
/// something equal to what was sent, and a shape that writes as an empty object writes without complaint.
/// </para>
/// </remarks>
[TestClass]
public class ToolWorkContextPayloadTests
{
    private static readonly IPayloadConverter Converter = TemporalPayloads.DataConverter.PayloadConverter;

    private static T RoundTrip<T>(T value) => Converter.ToValue<T>(Converter.ToPayload(value));

    private static TerraformWorkContext Terraform() =>
        new(
            new InstanceStepWork(Guid.NewGuid(), "init"),
            "aws/rds-postgres",
            "1.9.5",
            Guid.NewGuid(),
            new ArtifactCoordinate("Git", "https://example.invalid/modules.git", null, "v1.0.0", null, "rds"),
            new TargetConnection(null, false, "eu-west-1"),
            new S3StateBackend(
                "lembos-tfstate", "eu-west-1", "key.tfstate", new DynamoTableStateLock("lembos-tfstate-locks")),
            ["endpoint", "port"],
            """{"name":"northwind","stage":"prod"}""",
            IsPreview: false);

    // Why: the argument of Terraform's tool activities and the largest thing that crosses. It nests four records
    // of its own, and any one of them could carry a shape the converter refuses.
    [TestMethod]
    public void ATerraformWorkContext_SurvivesThePayloadConverter()
    {
        var context = Terraform();

        var returned = RoundTrip(context);

        // Field by field rather than as a whole. A record's generated equality compares its
        // IReadOnlyList member by reference, so two contexts carrying equal output names are never equal —
        // which says nothing about whether the context survived the trip.
        Assert.AreSequenceEqual([.. context.OutputNames], [.. returned.OutputNames]);
        Assert.AreEqual(context with { OutputNames = [] }, returned with { OutputNames = [] });
    }

    // Why: where the work keeps its state crosses as a record per backend; one the converter could not tell apart would
    // send an instance's state to the wrong backend, or none.
    [TestMethod]
    public void EveryBackend_SurvivesThePayloadConverter()
    {
        StateBackend[] states =
        [
            new PlatformStateBackend("0f/eu/1a"),
            new S3StateBackend("lembos-tfstate", "eu-west-1", "key.tfstate", new LockfileStateLock()),
            new KubernetesStateBackend("lembos-0123", "default")
        ];

        foreach (var state in states)
        {
            var context = Terraform() with { State = state, TargetId = null, Connection = null };

            Assert.AreEqual(state, RoundTrip(context).State);
        }
    }

    // Why: a tool's context crosses as its base, and the work goes to the fleet its record names. A context the
    // converter read back as another tool's would send Terraform's work to the Helm fleet.
    [TestMethod]
    public void EachToolsWorkContext_SurvivesThePayloadConverter_AsItsOwnRecord()
    {
        var terraform = Terraform();
        var helm = new HelmWorkContext(
            new InstanceStepWork(Guid.NewGuid(), "init"), "orders", "eu", "platform/orders", "3.16.2", Guid.NewGuid(),
            new ArtifactCoordinate("Oci", "ghcr.io/acme/charts", "orders", "1.0.0", null, null), "{}", Destroy: true,
            DriftIgnores: [new ObjectDriftIgnore("Deployment", null, ["/spec/replicas"])]);

        var asTerraform = Assert.IsInstanceOfType<TerraformWorkContext>(RoundTrip<ToolWorkContext>(terraform));
        var asHelm = Assert.IsInstanceOfType<HelmWorkContext>(RoundTrip<ToolWorkContext>(helm));

        Assert.AreEqual(terraform.State, asTerraform.State);
        Assert.AreEqual(terraform with { OutputNames = [] }, asTerraform with { OutputNames = [] });
        Assert.AreEqual(helm with { DriftIgnores = null }, asHelm with { DriftIgnores = null });
        Assert.AreEqual("Deployment", asHelm.DriftIgnores!.Single().Kind);
        Assert.AreSequenceEqual(["/spec/replicas"], asHelm.DriftIgnores!.Single().Paths.ToList());
        Assert.AreEqual(PlatformWorkflows.HelmExecutionQueue, asHelm.TaskQueue);
    }
}
