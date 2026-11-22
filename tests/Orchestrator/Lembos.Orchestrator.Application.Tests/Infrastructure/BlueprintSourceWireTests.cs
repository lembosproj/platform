using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Validation;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>A source on the way in and on the way out: one member per type, each with only its type's fields.</summary>
[TestClass]
public sealed class BlueprintSourceWireTests
{
    // Why: the member is the type. A registry read as a repository would be fetched with git, and its tag read as a
    // branch.
    [TestMethod]
    public void EachMemberSent_IsItsOwnTypesSource()
    {
        // When
        var git = BlueprintArtifactSourceMapping.ToSource(
            new BlueprintArtifactSourceInput(Git: new GitSourceInput("https://github.com/acme/infra", "v1.4.0", "modules/vpc")));
        var oci = BlueprintArtifactSourceMapping.ToSource(
            new BlueprintArtifactSourceInput(Oci: new OciSourceInput("ghcr.io", "acme/charts/web", "2.3.0", Digest: "sha256:abc")));

        // Then
        Assert.AreEqual(new GitSource("https://github.com/acme/infra", "v1.4.0", "modules/vpc"), git);
        Assert.AreEqual(new OciSource("ghcr.io", "acme/charts/web", "2.3.0", digest: "sha256:abc"), oci);
    }

    [TestMethod]
    public void ASourceGivenAsNoTypeOrTwo_IsRefused()
    {
        // When
        Action none = () => BlueprintArtifactSourceMapping.ToSource(new BlueprintArtifactSourceInput());
        Action two = () => BlueprintArtifactSourceMapping.ToSource(new BlueprintArtifactSourceInput(
            new GitSourceInput("https://github.com/acme/infra", "main"), new OciSourceInput("ghcr.io", "acme/web", "1.0.0")));

        // Then
        Assert.Contains("none was given", Assert.ThrowsExactly<OrchestratorDomainException>(none).Message);
        Assert.Contains("2 were given", Assert.ThrowsExactly<OrchestratorDomainException>(two).Message);
    }

    // Why: a member per type of source, and every one of them read. A member added with no arm would pass the schema
    // and be refused by a mapping that never heard of it.
    [TestMethod]
    public void EveryMember_IsRead() =>
        Assert.HasCount(Enum.GetValues<BlueprintArtifactSourceType>().Length, typeof(BlueprintArtifactSourceInput).GetProperties());

    // Why: the Portal reads a source by its type's fragment. A model of the wrong type, or one whose address is not the
    // domain's, would show a tag as a ref, or an address no credential prefix was matched against.
    [TestMethod]
    public void EachSource_IsReadAsItsOwnTypesModel()
    {
        // When
        var git = BlueprintArtifactSourceMapping.ToModel(new GitSource("git@github.com:acme/infra", "main"));
        var oci = BlueprintArtifactSourceMapping.ToModel(new OciSource("ghcr.io/acme", "charts/web", "2.3.0", "web"));

        // Then
        Assert.AreEqual(new GitSourceModel("git@github.com:acme/infra", null, null, "git@github.com:acme/infra", "main"), git);
        Assert.AreEqual(new OciSourceModel("ghcr.io/acme/charts/web", "web", null, "ghcr.io/acme", "charts/web", "2.3.0"), oci);
        Assert.AreEqual("Oci", oci.Type);
    }

    // Why: the sheet puts a refusal beside the field it names. Keyed by the member and its field, the Portal finds it
    // under the type's own fields — a refusal for no named field would show only at the bottom of the sheet.
    [TestMethod]
    public void AMissingField_IsRefusedUnderItsMember()
    {
        // When
        var git = new ProposeBlueprintDraftSourceCommandValidator().Validate(new ProposeBlueprintDraftSourceCommand(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null,
            new BlueprintArtifactSourceInput(Git: new GitSourceInput("https://github.com/acme/infra", ""))));
        var oci = new ProposeBlueprintDraftSourceCommandValidator().Validate(new ProposeBlueprintDraftSourceCommand(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null,
            new BlueprintArtifactSourceInput(Oci: new OciSourceInput("ghcr.io", "", "1.0.0"))));

        // Then
        Assert.AreEqual("Source.Git.Ref", git.Errors.Single().PropertyName);
        Assert.AreEqual("Source.Oci.Package", oci.Errors.Single().PropertyName);
    }
}
