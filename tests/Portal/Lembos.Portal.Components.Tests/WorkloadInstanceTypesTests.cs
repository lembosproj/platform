using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

[TestClass]
public class InstanceTypesTests
{
    // Why: the read side sends the subject type lowercased. An exact match turned every subject into plain text
    // with no link, and every resource into a component's glyph — and nothing failed to say so.
    [TestMethod]
    public void TheSubjectType_IsFoundWhateverTheCaseOfTheWireValue()
    {
        Assert.AreSame(EntityTypes.Resources, InstanceTypes.SubjectType("resource"));
        Assert.AreSame(EntityTypes.Components, InstanceTypes.SubjectType("component"));
        Assert.AreSame(EntityTypes.Resources, InstanceTypes.SubjectType("Resource"));
        Assert.IsNull(InstanceTypes.SubjectType("environment"));
    }
}
