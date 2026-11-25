using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// What an apply's step says it did to each resource, read from the events <c>terraform apply -json</c> prints, and what
/// its log shows: each event's own line.
/// </summary>
[TestClass]
public sealed class TerraformApplyLogTests
{
    private static string Hook(string type, string address, string action, string message, int? elapsed = null) =>
        $$$"""{"@level":"info","@message":"{{{message}}}","type":"{{{type}}}","hook":{"resource":{"addr":"{{{address}}}"},"action":"{{{action}}}"{{{(elapsed is { } seconds ? $",\"elapsed_seconds\":{seconds}" : "")}}}}}""";

    private static readonly PlannedChange[] Planned =
    [
        new("aws_s3_bucket.logs", ChangeAction.Create),
        new("aws_db_instance.main", ChangeAction.Replace),
        new("aws_iam_role.app", ChangeAction.Update),
        new("aws_sqs_queue.jobs", ChangeAction.Create)
    ];

    // Why: an apply that stopped part of the way left some resources made and others not; the log says so in hundreds of
    // lines, and the step's table has to say it per resource, or a reader retries without knowing what already stands.
    [TestMethod]
    public void AnApplyThatStopped_SaysWhatWasDone_WhatFailed_WhatWasLeftUnfinished_AndWhatWasNotReached()
    {
        // Given
        var log = new TerraformApplyLog();
        string[] lines =
        [
            Hook("apply_start", "aws_s3_bucket.logs", "create", "aws_s3_bucket.logs: Creating..."),
            Hook("apply_complete", "aws_s3_bucket.logs", "create", "aws_s3_bucket.logs: Creation complete after 3s", 3),
            Hook("apply_start", "aws_db_instance.main", "delete", "aws_db_instance.main: Destroying..."),
            Hook("apply_complete", "aws_db_instance.main", "delete", "aws_db_instance.main: Destruction complete after 40s", 40),
            Hook("apply_start", "aws_db_instance.main", "create", "aws_db_instance.main: Creating..."),
            Hook("apply_errored", "aws_db_instance.main", "create", "aws_db_instance.main: Creation errored after 12s", 12),
            Hook("apply_start", "aws_iam_role.app", "update", "aws_iam_role.app: Modifying...")
        ];

        // When
        foreach (var line in lines)
            log.Read(line);
        var changes = log.Changes(Planned, succeeded: false)!;

        // Then
        Assert.AreSequenceEqual(
            [ChangeOutcome.Done, ChangeOutcome.Failed, ChangeOutcome.Unfinished, ChangeOutcome.NotReached],
            [.. changes.Select(change => change.Outcome)]);
        Assert.AreEqual(3, changes[0].Seconds);
        Assert.AreEqual(52, changes[1].Seconds, "A replacement's time is its destroy and its create added together.");
        Assert.AreEqual(ChangeAction.Replace, changes[1].Action, "What the plan said it would do is kept.");
        Assert.IsNull(changes[3].Seconds);
    }

    // Why: the error Terraform gives for a resource belongs on that resource's row. Left only in the step's error, two
    // failures read as one block, and a reader matches each to its resource by hand.
    [TestMethod]
    public void TheErrorsAboutAResource_AreKeptWithIt_AndOneAboutNoneIsNot()
    {
        // Given
        var log = new TerraformApplyLog();
        log.Read(Hook("apply_start", "aws_db_instance.main", "create", "aws_db_instance.main: Creating..."));
        log.Read(Hook("apply_errored", "aws_db_instance.main", "create", "aws_db_instance.main: Creation errored after 12s", 12));

        // When
        log.Read(
            """{"@level":"error","@message":"Error: creating DB Instance","type":"diagnostic","diagnostic":{"severity":"error","summary":"creating DB Instance","detail":"storage too small","address":"aws_db_instance.main"}}""");
        log.Read(
            """{"@level":"error","@message":"Error: tagging DB Instance","type":"diagnostic","diagnostic":{"severity":"error","summary":"tagging DB Instance","address":"aws_db_instance.main"}}""");
        log.Read(
            """{"@level":"error","@message":"Error: provider crashed","type":"diagnostic","diagnostic":{"severity":"error","summary":"provider crashed","detail":""}}""");
        var changes = log.Changes(Planned, succeeded: false)!;

        // Then
        Assert.AreEqual("creating DB Instance\n\nstorage too small\n\ntagging DB Instance", changes[1].Error, "Every error it got, in order.");
        Assert.IsTrue(changes.Where((_, index) => index != 1).All(change => change.Error is null));
    }

    // Why: an apply that went through applied the whole plan; a resource whose events were not read must not read as not
    // reached when Terraform says every change was made.
    [TestMethod]
    public void AnApplyThatWentThrough_DidEveryChangeThePlanHeld()
    {
        var log = new TerraformApplyLog();
        log.Read(Hook("apply_complete", "aws_s3_bucket.logs", "create", "aws_s3_bucket.logs: Creation complete after 2s", 2));

        var changes = log.Changes(Planned, succeeded: true)!;

        Assert.IsTrue(changes.All(change => change.Outcome == ChangeOutcome.Done));
        Assert.AreEqual(2, changes[0].Seconds);
    }

    // Why: the log is what a person reads; the events are for the table. Each event shows as the line Terraform would have
    // printed, a diagnostic with its detail, and a line that is not an event as it was.
    [TestMethod]
    public void TheLog_ShowsEachEventsOwnLine_AndADiagnosticsDetail()
    {
        var log = new TerraformApplyLog();
        const string diagnostic =
            """{"@level":"error","@message":"Error: creating DB Instance","type":"diagnostic","diagnostic":{"severity":"error","summary":"creating DB Instance","detail":"InvalidParameterValue: storage too small"}}""";

        Assert.AreEqual("aws_s3_bucket.logs: Creating...", log.Read(Hook("apply_start", "aws_s3_bucket.logs", "create", "aws_s3_bucket.logs: Creating...")));
        Assert.AreEqual("Error: creating DB Instance\n\nInvalidParameterValue: storage too small\n", log.Read(diagnostic));
        Assert.AreEqual("panic: something else", log.Read("panic: something else"));

        var readable = TerraformApplyLog.Readable($"{Hook("apply_start", "a.b", "create", "a.b: Creating...")}\nplain line\n");
        Assert.AreEqual("a.b: Creating...\nplain line\n", readable.ReplaceLineEndings("\n"));
    }

    // Why: a plan that could not be read resource by resource names nothing, so the apply has no rows to fill in either.
    [TestMethod]
    public void APlanThatNamedNothing_GivesNoRows()
    {
        Assert.IsNull(new TerraformApplyLog().Changes(null, succeeded: true));
    }
    // Why: a create the tool lost track of leaves the resource standing, and azurerm names its ID in the error. Kept on
    // the row, it is what adopting the resource imports; any other error names nothing to adopt.
    [TestMethod]
    public void AnAlreadyExistsError_NamesTheIdOfWhatStands_OnItsRow()
    {
        // Given
        var log = new TerraformApplyLog();
        log.Read(Hook("apply_start", "aws_s3_bucket.logs", "create", "aws_s3_bucket.logs: Creating..."));
        log.Read(
            """{"@level":"error","@message":"Error: creating","type":"diagnostic","diagnostic":{"severity":"error","summary":"A resource with the ID \"/subscriptions/s/resourceGroups/g/providers/Microsoft.Network/virtualNetworks/v/subnets/snet-1\" already exists - to be managed via Terraform this resource needs to be imported into the State. Please see the resource documentation for \"azurerm_subnet\" for more information.","address":"aws_s3_bucket.logs"}}""");
        log.Read(
            """{"@level":"error","@message":"Error: creating DB Instance","type":"diagnostic","diagnostic":{"severity":"error","summary":"creating DB Instance","detail":"storage too small","address":"aws_db_instance.main"}}""");

        // When
        var changes = log.Changes(Planned, succeeded: false)!;

        // Then
        Assert.AreEqual("/subscriptions/s/resourceGroups/g/providers/Microsoft.Network/virtualNetworks/v/subnets/snet-1", changes[0].ExistingId);
        Assert.IsNull(changes[1].ExistingId);
    }
}
