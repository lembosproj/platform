using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// Where a Terraform level keeps its state, as the tool sheet edits it: what the level says now, read into the sheet,
/// and only the chosen backend's fields sent back (ADR011, ADR012).
/// </summary>
[TestClass]
public class TerraformStateDraftTests
{
    // Why: a level saying nothing keeps its state with Lembos, so the sheet opening on it must say so rather than
    // offering an S3 key the level never named.
    [TestMethod]
    public void ALevelThatSaysNothing_OpensOnLembos_AndSendsLembos()
    {
        var draft = TerraformStateDraft.From(null);

        Assert.AreEqual(TerraformStateType.Platform, draft.Type);
        Assert.AreEqual("Platform", draft.ToInput().Type);
        Assert.IsNull(draft.ToInput().Key);
    }

    // Why: the server refuses a field another backend takes, so what was typed for one backend and left behind when
    // the author chose another must never be sent with it.
    [TestMethod]
    public void OnlyTheChosenBackendsFields_AreSent()
    {
        // Given
        var draft = new TerraformStateDraft
        {
            Type = TerraformStateType.S3,
            S3Key = " aws ",
            Prefix = "platform",
            LockTable = "locks",
            KubernetesKey = "kubernetes.ops",
            Namespace = "tfstate",
            AzureKey = "azure",
            AzurePrefix = "levels",
            GcsKey = "gcp",
            GcsPrefix = "state"
        };

        // When
        var s3 = draft.ToInput();
        draft.Lockfile = true;
        var lockfile = draft.ToInput();
        draft.Type = TerraformStateType.Kubernetes;
        var cluster = draft.ToInput();
        draft.Type = TerraformStateType.AzureRm;
        var azure = draft.ToInput();
        draft.Type = TerraformStateType.Gcs;
        var gcs = draft.ToInput();

        // Then
        Assert.AreEqual(("S3", "aws", "platform", "locks", (string?)null), (s3.Type, s3.Key, s3.Prefix, s3.LockTable, s3.Namespace));
        Assert.IsTrue(lockfile.Lockfile);
        Assert.IsNull(lockfile.LockTable);
        Assert.AreEqual(("Kubernetes", "kubernetes.ops", "tfstate", (string?)null), (cluster.Type, cluster.Key, cluster.Namespace, cluster.Prefix));
        Assert.AreNotEqual(true, cluster.Lockfile);
        Assert.AreEqual(("AzureRm", "azure", "levels", (string?)null), (azure.Type, azure.Key, azure.Prefix, azure.Namespace));
        Assert.AreEqual(("Gcs", "gcp", "state", (string?)null), (gcs.Type, gcs.Key, gcs.Prefix, gcs.LockTable));
    }
}
