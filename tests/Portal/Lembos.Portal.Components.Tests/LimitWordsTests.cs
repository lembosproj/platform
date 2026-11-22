using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Lembos.Portal.Components.Shared.Contract;

namespace Lembos.Portal.Components.Tests;

/// <summary>A blueprint's limits as the inputs table says them, and as the sheet's fields hold and send them (ADR014).</summary>
[TestClass]
public class LimitWordsTests
{
    private static IInputLimitFields Limit(string path, string keyword, string value) =>
        Stub.Of<IInputLimitFields>(new { Path = path, Keyword = keyword, Word = LimitValues.Word(keyword), Value = value });

    // Why: the table shows a limit under the tool's type it narrows. Said as JSON Schema words, or a list's limits
    // run into its items', a reader could not tell what a spec may send without opening the sheet.
    [TestMethod]
    public void Limits_ReadAsAPlaceIsScanned_WithAListsItemsSaidApart()
    {
        // Given
        IInputLimitFields[] limits =
        [
            Limit(string.Empty, "Maximum", "20"),
            Limit("name", "MinLength", "3"),
            Limit("name", "MaxLength", "20"),
            Limit("size", "Enum", """["small","medium",3]"""),
            Limit("zones", "MaxItems", "3"),
            Limit("zones", "UniqueItems", "true"),
            Limit("zones.[]", "Pattern", "\"^eu-\"")
        ];

        // Then
        Assert.AreEqual("at most 20", LimitWords.At(limits, string.Empty));
        Assert.AreEqual("3 to 20 characters", LimitWords.At(limits, "name"));
        Assert.AreEqual("only small, medium, 3", LimitWords.At(limits, "size"));
        Assert.AreEqual("at most 3 items, no repeats; each item matches ^eu-", LimitWords.At(limits, "zones"));
        Assert.IsNull(LimitWords.At(limits, "region"));
    }

    // Why: allowed values are typed as a list, not as JSON. A number typed there sent as a string would be refused as
    // a value the type does not take, and a word sent unquoted would not be JSON at all.
    [TestMethod]
    public void AllowedValues_AreSentAsJson_EachAsWhatItIs()
    {
        Assert.AreEqual("""["small",3,true,"4"]""", LimitValues.ToJson(LimitValues.Enum, " small, 3 , true, \"4\" "));
        Assert.AreEqual("small, 3, true, 4", LimitValues.ToText(LimitValues.Enum, """["small",3,true,"4"]"""));
        Assert.AreEqual("^eu-", LimitValues.ToText(LimitValues.Pattern, "\"^eu-\""));
        Assert.AreEqual("maximum is a number.", LimitValues.Problem(LimitValues.Maximum, "twenty"));
        Assert.IsNull(LimitValues.Problem(LimitValues.Maximum, "2.5"));
    }

    // Why: a limit typed before the type changed stays in the sheet's fields. Sent for a place the type no longer has,
    // or with a keyword its kind there does not take, it would be refused for a field the reader can no longer see.
    [TestMethod]
    public void ASave_SendsTheLimits_TheTypeStillTakes()
    {
        // Given
        var input = Stub.Of<IInputDefinitionFields>(new
        {
            Name = "size",
            Required = false,
            TypeSchema = """{"type":"object","properties":{"tier":{"type":"string"},"zones":{"type":"array","items":{"type":"string"}}}}""",
            Limits = Stub.ListFor<IInputDefinitionFields>("Limits",
                new { Path = "tier", Keyword = "Enum", Word = "enum", Value = """["small","medium"]""" },
                new { Path = "zones", Keyword = "MaxItems", Word = "maxItems", Value = "3" })
        });

        // When
        var draft = InputDraft.From(input);
        draft.LimitsAt("tier")[LimitValues.MaxLength] = "8";
        draft.LimitsAt("region")[LimitValues.MaxLength] = "4";
        draft.LimitsAt("zones")[LimitValues.Pattern] = "^eu-";
        var sent = draft.LimitInputs().Select(limit => $"{limit.Path}:{limit.Keyword}={limit.Value}").Order(StringComparer.Ordinal).ToList();

        // Then
        Assert.AreEqual("small, medium", draft.LimitsAt("tier")[LimitValues.Enum]);
        Assert.AreSequenceEqual(["tier:Enum=[\"small\",\"medium\"]", "tier:MaxLength=8", "zones:MaxItems=3"], sent);
    }
}
