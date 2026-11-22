using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Credentials;
using Lembos.Portal.Components.Platform.Credentials.Dialogs;
using Lembos.Portal.Components.Platform.ExecutionTargets;
using Lembos.Portal.Components.Platform.ExecutionTargets.Dialogs;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The types the Portal registers, credentials' and targets': each with a draft its sheets edit and the fields component
/// that edits it, and each draft sent as its own type's member.
/// </summary>
[TestClass]
public class CredentialTypeTests
{
    private static IEnumerable<CredentialTypeDescriptor> Offered =>
        CredentialForm.Registrable.SelectMany(provider => provider.Types).Select(CredentialTypes.Of);

    // Why: the register sheet offers every type its providers list. One with no draft, or whose fields component edits
    // another draft, would open a sheet that fails as it renders.
    [TestMethod]
    public void EveryTypeOffered_HasADraft_AndFieldsThatEditIt()
    {
        foreach (var type in Offered)
        {
            var draft = type.NewDraft?.Invoke();

            Assert.IsNotNull(draft, type.Type);
            Assert.AreEqual(type.Type, draft.Type);
            Assert.AreEqual(
                typeof(CredentialFieldsBase<>).MakeGenericType(draft.GetType()), type.Fields!.BaseType, type.Type);
        }
    }

    // Why: the input is @oneOf and the server reads the member as the type. A draft sending another type's member, or
    // two, would register a credential of a type nobody chose — or be refused for a reason the sheet cannot show.
    [TestMethod]
    public void EachDraft_IsSentAsItsOwnTypesMemberAlone()
    {
        foreach (var type in Offered)
            Assert.AreSequenceEqual([type.Type], SetMembers(type.NewDraft!().ToInput()), type.Type);
    }

    // Why: a credential registered with a target is issued where the target is, which its sheet asks for once. A draft
    // that dropped the target's emulator or server would be checked somewhere the target is not.
    [TestMethod]
    public void ADraftRegisteredWithATarget_IsIssuedWhereTheTargetIs()
    {
        // Given
        var role = new AwsRoleDraft { RoleArn = "arn:aws:iam::000000000000:role/deployer" };
        var token = new KubeTokenDraft { Token = "token" };

        // When
        role.IssuedAt(new AwsAccountConnectionDraft { AccountId = "000000000000", EmulatorUrl = "https://floci.test:4566" }.Issuer);
        token.IssuedAt(new KubernetesClusterConnectionDraft { ServerUrl = "https://k8s.test:6443", CertificateAuthority = "Q0E=" }.Issuer);

        // Then
        Assert.AreEqual("https://floci.test:4566", role.ToInput().AwsRole!.EmulatorUrl);
        Assert.AreEqual("https://k8s.test:6443", token.ToInput().KubeToken!.ServerUrl);
        Assert.AreEqual("Q0E=", token.ToInput().KubeToken!.CertificateAuthority);
    }

    // Why: a rotation replaces the secret with who it authenticates as, starting from who that is now. A draft that
    // started empty would make every field be typed again, and one that kept a secret would send it back.
    [TestMethod]
    public void ARotation_StartsFromWhoItIsNow_WithNoSecret()
    {
        // Given
        var draft = new AwsAccessKeyDraft();

        // When
        draft.Load(Stub.Of<IGetCredential_Credential_AwsAccessKeyCredential>(
            new { AccessKeyId = "AKIAEXAMPLE", EmulatorUrl = "https://floci.test:4566" }));

        // Then
        var input = draft.ToInput().AwsAccessKey!;
        Assert.AreEqual("AKIAEXAMPLE", input.AccessKeyId);
        Assert.AreEqual(string.Empty, input.SecretAccessKey);
        Assert.IsNull(input.Partition);
    }

    // Why: the connection input is @oneOf too. A draft sent under another type's member would register a target of the
    // wrong type, and one sent under two would be refused.
    [TestMethod]
    public void EachTargetDraft_IsSentAsItsOwnTypesMemberAlone()
    {
        foreach (var type in new[] { "AwsAccount", "KubernetesCluster", "CloudflareAccount", "AzureSubscription", "GcpProject" })
        {
            var target = TargetTypes.Of(type)!;

            Assert.AreSequenceEqual([type], SetMembers(target.NewDraft().ToInput()), type);
            Assert.IsTrue(typeof(TargetConnectionFieldsBase<>).MakeGenericType(
                target.Fields.BaseType!.GetGenericArguments()[0]).IsAssignableFrom(target.Fields), type);
        }
    }

    // Why: an edit sends the connection whole. One that started empty, or left the state bucket out, would move the
    // target or take its bucket away by saving an emulator's new address.
    [TestMethod]
    public void AnEdit_StartsFromWhereTheTargetIsNow_AndSendsItAllBack()
    {
        // Given
        var draft = new AwsAccountConnectionDraft();

        // When
        draft.Load(Stub.Of<IGetExecutionTargetConnection_ExecutionTarget_AwsAccountTarget>(new
        {
            EmulatorUrl = "https://floci.test:4566",
            AccountId = "000000000000",
            Partition = AwsPartition.AwsUsGov,
            UsePathStyle = true,
            StateBucket = Stub.For<IAwsAccountConnectionEditFields>("StateBucket", new { BucketName = "state", Region = "us-gov-west-1" })
        }));

        // Then
        var sent = draft.ToInput().AwsAccount!;
        Assert.AreEqual("000000000000", sent.AccountId);
        Assert.AreEqual("aws-us-gov", sent.Partition);
        Assert.IsTrue(sent.UsePathStyle);
        Assert.AreEqual("state", sent.StateBucket!.BucketName);
        Assert.AreEqual("us-gov-west-1", sent.StateBucket.Region);
    }

    // Why: an edit sends a subscription's connection whole, its state storage with it; left out, saving a new emulator
    // address would take the storage away, and the next run would make storage anew and find no state.
    [TestMethod]
    public void ASubscriptionsEdit_SendsItsStateStorageBack_AndNoneWhenItsLocationIsCleared()
    {
        // Given
        var draft = new AzureSubscriptionConnectionDraft();
        draft.Load(Stub.Of<IGetExecutionTargetConnection_ExecutionTarget_AzureSubscriptionTarget>(new
        {
            EmulatorUrl = (string?)null,
            SubscriptionId = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d",
            Cloud = AzureCloud.UsGovernment,
            StateStorage = Stub.For<IAzureSubscriptionConnectionEditFields>("StateStorage", new
            {
                ResourceGroup = "tfstate-rg",
                StorageAccount = "acmetfstate",
                Container = "tfstate",
                Location = "usgovvirginia"
            })
        }));

        // When
        var sent = draft.ToInput().AzureSubscription!;
        draft.StateStorageAccount = " ";
        var unnamed = draft.ToInput().AzureSubscription!;
        draft.StateLocation = null;
        var cleared = draft.ToInput().AzureSubscription!;

        // Then
        Assert.AreEqual("usgovernment", sent.Cloud);
        Assert.AreEqual(("tfstate-rg", "acmetfstate", "tfstate", "usgovvirginia"),
            (sent.StateStorage!.ResourceGroup, sent.StateStorage.StorageAccount, sent.StateStorage.Container, sent.StateStorage.Location));
        Assert.AreEqual(("usgovvirginia", null), (unnamed.StateStorage!.Location, unnamed.StateStorage.StorageAccount));
        Assert.IsNull(cleared.StateStorage);
    }

    // Why: as a subscription's storage, a project's state bucket goes back whole with every edit; left out, saving a new
    // emulator address would take the bucket away, and the next run would make one anew and find no state.
    [TestMethod]
    public void AProjectsEdit_SendsItsStateBucketBack_AndNoneWhenItsLocationIsCleared()
    {
        // Given
        var draft = new GcpProjectConnectionDraft();
        draft.Load(Stub.Of<IGetExecutionTargetConnection_ExecutionTarget_GcpProjectTarget>(new
        {
            EmulatorUrl = (string?)null,
            ProjectId = "acme-prod",
            UniverseDomain = "googleapis.com",
            GcsStateBucket = Stub.For<IGcpProjectConnectionEditFields>("GcsStateBucket", new
            {
                Location = "EU",
                BucketName = "acme-tfstate"
            })
        }));

        // When
        var sent = draft.ToInput().GcpProject!;
        draft.StateBucketName = " ";
        var unnamed = draft.ToInput().GcpProject!;
        draft.StateLocation = null;
        var cleared = draft.ToInput().GcpProject!;

        // Then
        Assert.AreEqual(("EU", "acme-tfstate"), (sent.StateBucket!.Location, sent.StateBucket.BucketName));
        Assert.AreEqual(("EU", null), (unnamed.StateBucket!.Location, unnamed.StateBucket.BucketName));
        Assert.IsNull(cleared.StateBucket);
    }

    /// <summary>The members an input sets, by name — which is its type's.</summary>
    private static List<string> SetMembers(object input) =>
    [
        .. input.GetType().GetProperties()
            .Where(property => property.GetValue(input) is not null)
            .Select(property => property.Name)
    ];
}
