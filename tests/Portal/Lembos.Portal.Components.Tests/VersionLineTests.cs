using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Versions;

namespace Lembos.Portal.Components.Tests;

/// <summary>What a list of versions says of each in a line: when, by whom, where it is in use, and why it was given up.</summary>
[TestClass]
public sealed class VersionLineTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static IVersionAuditFields Audit(DateTimeOffset? published = null, string? reason = null) =>
        Stub.Of<IVersionAuditFields>(new
        {
            CreatedAt = Now.AddHours(-9),
            CreatedBy = Stub.For<IVersionAuditFields>(nameof(IVersionAuditFields.CreatedBy),
                new { Id = Guid.CreateVersion7(), Name = "Ana Diaz", Type = ActorType.User }),
            PublishedAt = published,
            PublishedBy = published is null
                ? null
                : Stub.For<IVersionAuditFields>(nameof(IVersionAuditFields.PublishedBy),
                    new { Id = Guid.CreateVersion7(), Name = "Lembos Platform", Type = ActorType.ServiceAccount }),
            Reason = reason
        });

    // Why: the row read the same line on every version. It says when and by whom each was published, a draft when and by
    // whom it was started, then where it is in use, and a version given up why.
    [TestMethod]
    public void AVersionsLine_SaysWhenAndByWhom_WhereItIsUsed_AndWhyItWasGivenUp()
    {
        Assert.AreEqual("Published 7 h ago by Lembos Platform · running in 3 slots",
            VersionLine.Of(Audit(published: Now.AddHours(-7)), VersionStatus.Published, VersionLine.Running(3)));
        Assert.AreEqual("Started 9 h ago by Ana Diaz",
            VersionLine.Of(Audit(), VersionStatus.Draft, VersionLine.Running(0)));
        Assert.AreEqual("Published 7 h ago by Lembos Platform · withdrawn: It leaks its secrets.",
            VersionLine.Of(Audit(published: Now.AddHours(-7), reason: "It leaks its secrets."), VersionStatus.Withdrawn, null));
    }

    // Why: each kind says where its versions are in use in its own words, and says nothing where none is.
    [TestMethod]
    public void WhereAVersionIsUsed_IsSaidForEachKind()
    {
        Assert.AreEqual("running in 1 slot", VersionLine.Running(1));
        Assert.IsNull(VersionLine.Running(0));
        Assert.AreEqual("built in the foundation and 2 slots", VersionLine.Built(foundation: true, slots: 2));
        Assert.AreEqual("built in the foundation", VersionLine.Built(foundation: true, slots: 0));
        Assert.IsNull(VersionLine.Built(foundation: false, slots: 0));
        Assert.AreEqual("used by 3 components", VersionLine.UsedBy(3, "component"));
        Assert.AreEqual("used by 1 environment", VersionLine.UsedBy(1, "environment"));
    }
}
