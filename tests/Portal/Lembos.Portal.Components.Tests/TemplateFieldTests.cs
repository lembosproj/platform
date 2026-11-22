using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Tests;

/// <summary>A template's names, offered inside each {{ }} as it is typed.</summary>
[TestClass]
public class TemplateFieldTests
{
    private static readonly string[] Names = ["component.name", "environment.name", "environment.outputs.ingress_domain"];

    // Why: the list opens only while an expression is being written — after an unclosed {{ — and a name picked closes
    // it with the text before kept, so a template is built a name at a time and never loses what was typed.
    [TestMethod]
    public void AfterAnUnclosedBrace_TheMatchingNamesCompleteIt_KeepingWhatCameBefore()
    {
        Assert.AreSequenceEqual(
            ["{{ component.name }}.{{ environment.name }}", "{{ component.name }}.{{ environment.outputs.ingress_domain }}"],
            TemplateField.Completions("{{ component.name }}.{{ env", Names).ToList());
        Assert.HasCount(3, TemplateField.Completions("{{", Names).ToList());
    }

    [TestMethod]
    public void WithEveryBraceClosed_NothingIsOffered()
    {
        Assert.IsEmpty(TemplateField.Completions("{{ component.name }}.example.com", Names).ToList());
        Assert.IsEmpty(TemplateField.Completions("plain", Names).ToList());
        Assert.IsEmpty(TemplateField.Completions(null, Names).ToList());
    }
}
