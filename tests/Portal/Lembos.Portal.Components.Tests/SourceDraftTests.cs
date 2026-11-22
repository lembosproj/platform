using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The types of source a level's artifact is fetched from: each with a draft the source sheet edits, the fields
/// component that edits it, and the draft sent as its own type's member.
/// </summary>
[TestClass]
public class SourceDraftTests
{
    /// <summary>A git source as a page reads one: what every source has, and its type's own fields.</summary>
    /// <remarks>Declared here: the generated types that join the two are named after whichever operation is read first.</remarks>
    public interface IGitSource : IBlueprintSource, IGitSourceFields
    {
    }

    /// <inheritdoc cref="IGitSource"/>
    public interface IOciSource : IBlueprintSource, IOciSourceFields
    {
    }

    // Why: the sheet draws the fields of whichever type is chosen. A type with no draft, or whose fields component edits
    // another type's draft, would open a sheet that fails as it renders.
    [TestMethod]
    public void EveryType_HasADraft_AndFieldsThatEditIt()
    {
        foreach (var type in BlueprintSourceTypes.All)
        {
            var draft = type.NewDraft();

            Assert.AreEqual(type.Type, draft.Type);
            Assert.AreEqual(typeof(SourceFieldsBase<>).MakeGenericType(draft.GetType()), type.Fields.BaseType, type.Type);
        }
    }

    // Why: the input is @oneOf and the server reads the member as the type. A draft sending another type's member would
    // fetch a registry with git.
    [TestMethod]
    public void EachDraft_IsSentAsItsOwnTypesMemberAlone()
    {
        foreach (var type in BlueprintSourceTypes.All)
        {
            var input = type.NewDraft().ToInput();
            var set = input.GetType().GetProperties().Where(property => property.GetValue(input) is not null);

            Assert.AreSequenceEqual([type.Type], [.. set.Select(property => property.Name)], type.Type);
        }
    }

    // Why: "Check and save" waits for a complete draft. One complete without its tag would ask the fleet to fetch
    // nothing, and one never complete would keep the button off for good.
    [TestMethod]
    public void ADraft_IsCompleteOnceItsTypesRequiredFieldsAreSaid()
    {
        // Given
        var git = new GitSourceDraft { Url = "https://github.com/acme/infra", Ref = " " };
        var oci = new OciSourceDraft { Registry = "ghcr.io", Package = "acme/web" };

        // When
        var before = (git.IsComplete, oci.IsComplete);
        git.Ref = "main";
        oci.Tag = "1.0.0";

        // Then
        Assert.AreEqual((false, false), before);
        Assert.IsTrue(git.IsComplete);
        Assert.IsTrue(oci.IsComplete);
    }

    // Why: the sheet starts from the source the level holds and sends it back whole. A draft that dropped the path or
    // the digest would move the level to another module, or unpin it, by saving a new tag.
    [TestMethod]
    public void AnEdit_StartsFromTheSourceAsItIs_AndSendsItAllBack()
    {
        // Given
        var draft = new OciSourceDraft();

        // When
        draft.Load(Stub.Of<IOciSource>(new
        {
            Type = "Oci",
            Registry = "ghcr.io",
            Package = "acme/modules",
            Tag = "1.4.0",
            Path = "network",
            Digest = "sha256:abc"
        }));

        // Then
        var sent = draft.ToInput().Oci!;
        Assert.AreEqual(("ghcr.io", "acme/modules", "1.4.0"), (sent.Registry, sent.Package, sent.Tag));
        Assert.AreEqual(("network", "sha256:abc"), (sent.Path, sent.Digest));
    }

    [TestMethod]
    public void ASourceInOneLine_IsWhereItIs_ThenWhatItIsFetchedAt()
    {
        // Given
        var git = Stub.Of<IGitSource>(new { Address = "https://github.com/acme/infra", Ref = "v1.4.0" });
        var oci = Stub.Of<IOciSource>(new { Address = "ghcr.io/acme/web", Tag = "2.3.0" });

        // Then
        Assert.AreEqual("https://github.com/acme/infra#v1.4.0", BlueprintSourceTypes.Coordinate(git));
        Assert.AreEqual("ghcr.io/acme/web#2.3.0", BlueprintSourceTypes.Coordinate(oci));
    }
}
