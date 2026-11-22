using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// Reporting a state lock another run holds (ADR012) — terraform's half of recovery, which is a report
/// rather than a repair.
/// </summary>
[TestClass]
public class TerraformLockReportTests
{
    // Terraform's own wording, colour escapes and diagnostic border included: the platform does not pass
    // -no-color to the commands it streams, so the transcript this is read from carries them. ⎋ stands for
    // the escape byte, which a raw literal cannot spell.
    private static readonly string Held = RawHeld.Replace("⎋", "\u001b");

    private const string RawHeld = """
        ⎋[31m╷⎋[0m⎋[0m
        ⎋[31m│⎋[0m ⎋[0m⎋[1m⎋[31mError: ⎋[0m⎋[0m⎋[1mError acquiring the state lock⎋[0m
        ⎋[31m│⎋[0m ⎋[0m
        ⎋[31m│⎋[0m ⎋[0mError message: operation error DynamoDB: PutItem, ConditionalCheckFailedException
        ⎋[31m│⎋[0m ⎋[0mLock Info:
        ⎋[31m│⎋[0m ⎋[0m  ID:        6b2f1c9e-3f0a-4d1e-9c55-0a1b2c3d4e5f
        ⎋[31m│⎋[0m ⎋[0m  Path:      lembos-state/eu-west/terraform.tfstate
        ⎋[31m│⎋[0m ⎋[0m  Operation: OperationTypeApply
        ⎋[31m│⎋[0m ⎋[0m  Who:       runner@worker-7
        ⎋[31m│⎋[0m ⎋[0m  Version:   1.9.5
        ⎋[31m│⎋[0m ⎋[0m  Created:   2026-09-27 08:14:33.1 +0000 UTC
        """;

    // Why: the lock id is the one thing a person needs to release it, and the one thing a transcript of
    // forty lines hides best.
    [TestMethod]
    public void AHeldLockIsReadWithWhoHoldsIt()
    {
        var held = TerraformLockReport.From(Held);

        Assert.IsNotNull(held);
        Assert.AreEqual("6b2f1c9e-3f0a-4d1e-9c55-0a1b2c3d4e5f", held.Id);
        Assert.AreEqual("runner@worker-7", held.Who);
        Assert.AreEqual("OperationTypeApply", held.Operation);
    }

    // Why: releasing a lock is a person's act. The report must say how, and must not claim the platform will.
    [TestMethod]
    public void TheReportSaysHowAPersonReleasesIt()
    {
        var described = TerraformLockReport.From(Held)!.Describe();

        Assert.Contains("terraform force-unlock 6b2f1c9e-3f0a-4d1e-9c55-0a1b2c3d4e5f", described);
        Assert.Contains("does not release a lock on its own", described);
    }

    [TestMethod]
    public void AFailureThatIsNotALockReportsNone()
    {
        Assert.IsNull(TerraformLockReport.From("Error: Invalid provider configuration\n  ID:        not-a-lock"));
    }
}
