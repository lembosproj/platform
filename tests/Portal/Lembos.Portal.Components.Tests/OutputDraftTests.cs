using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;

namespace Lembos.Portal.Components.Tests;

/// <summary>An output as the editor sends it: one member, named for where its value comes from.</summary>
[TestClass]
public class OutputDraftTests
{
    // Why: the server takes one member of an output's source and reads its scope from the member a reference is sent
    // under. A values.* read sent as a context name, or a whole secret sent with an empty key, would be refused or read
    // a key that is not there.
    [TestMethod]
    public void EachSource_IsSentAsItsOwnMember()
    {
        // Given
        var read = new OutputDraft { Name = "host", Source = OutputDraft.Reference, ReadFrom = " values.ingress.host " };
        var whole = new OutputDraft { Name = "credentials", Source = OutputDraft.Secret, SecretName = "{{ release.name }}-db", SecretKey = " " };
        var own = new OutputDraft { Name = "password", Source = OutputDraft.Own, Sensitive = true };

        // When
        var readSent = read.ToInput();
        var wholeSent = whole.ToInput();
        var ownSent = own.ToInput();

        // Then
        Assert.AreEqual("ingress.host", readSent.Reference!.ResolvedInput);
        Assert.IsNull(readSent.Reference.Context);
        Assert.AreEqual("{{ release.name }}-db", wholeSent.Secret!.Name);
        Assert.IsNull(wholeSent.Secret.Key, "a whole secret is sent with no key, not an empty one");
        Assert.IsTrue(ownSent.Own!.Sensitive);
        Assert.IsNull(ownSent.Template);

        var extract = new OutputDraft
        {
            Name = "address",
            Source = OutputDraft.Extract,
            ObjectApiVersion = " networking.k8s.io/v1 ",
            ObjectKind = "Ingress",
            ObjectName = "{{ release.name }}",
            FieldPath = ".status.loadBalancer.ingress[0].hostname"
        };
        Assert.AreEqual("networking.k8s.io/v1", extract.ToInput().Extract!.ApiVersion);
        Assert.IsNull(extract.Problem());
        Assert.IsNotNull(new OutputDraft { Name = "address", Source = OutputDraft.Extract, ObjectKind = "Ingress" }.Problem());
    }

    // Why: an output opened again must save as it was read. Read with its key lost, a secret saved unchanged would turn
    // one key's value into the whole secret, or the other way round.
    [TestMethod]
    public void ASecretOutput_IsReadBackWithItsKey_OrAsTheWholeSecret()
    {
        // Given
        var keyed = Output("password", Stub.ForShape<IOutputDefinitionFields, ISecretOutputFields>(
            "Source", new { Sensitive = true, Name = "db", Key = "password" }));
        var whole = Output("credentials", Stub.ForShape<IOutputDefinitionFields, ISecretOutputFields>(
            "Source", new { Sensitive = true, Name = "db" }));

        // When
        var keyedDraft = OutputDraft.From(keyed);
        var wholeDraft = OutputDraft.From(whole);

        // Then
        Assert.AreEqual(OutputDraft.Secret, keyedDraft.Source);
        Assert.AreEqual("password", keyedDraft.ToInput().Secret!.Key);
        Assert.IsNull(wholeDraft.ToInput().Secret!.Key);
    }

    private static IOutputDefinitionFields Output(string name, object source) =>
        Stub.Of<IOutputDefinitionFields>(new { Name = name, Source = source });
}
