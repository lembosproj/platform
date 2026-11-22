using Bunit;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Lembos.Portal.Components.Shared.Schema;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

[TestClass]
public class InputBuilderTests : PortalTestContext
{
    // Why: the sheet's Add button is enabled by the draft's Problem(), which the sheet computes, not the builder. The
    // builder told it nothing, so Add kept the state it had for an empty draft — disabled — however the input was filled
    // in, and no input could be added to a blueprint from the Portal. The output builder was fixed the same way.
    [TestMethod]
    public void EditingTheInput_TellsTheSheet_SoItsAddButtonFollowsTheDraft()
    {
        Render<MudPopoverProvider>();
        var draft = new InputDraft();
        var changes = 0;

        var cut = Render<InputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, draft)
            .Add(builder => builder.BlueprintType, "Component")
            .Add(builder => builder.Changed, () => changes++));

        Assert.IsNotNull(draft.Problem());

        cut.Find("input[aria-label='Name']").Input("replicas");

        Assert.IsGreaterThan(0, changes);
        Assert.IsNull(draft.Problem());
    }

    // Why: a module's input took its name, type, required flag and default from the module at every import, yet its
    // sheet offered them as fields: a change there lasted until the next import undid it, with nothing said. Who
    // provides it is the version's, and stays a field.
    [TestMethod]
    public void WhereTheModuleDeclaresTheInput_WhatItDeclaresIsRead_AndWhoProvidesItIsChosen()
    {
        Render<MudPopoverProvider>();
        var draft = new InputDraft
        {
            OpenedAs = "size",
            Name = "size",
            Type = SchemaTypeDraft.From("""{"type":"object","properties":{"cpu":{"type":"string"}}}""")
        };
        var declared = Stub.Of<Lembos.Orchestrator.GraphQL.Client.IToolInputComparisonFields>(new
        {
            Name = "size",
            Comparison = "Same",
            Aspects = (IReadOnlyList<string>)[],
            Declared = Stub.For<Lembos.Orchestrator.GraphQL.Client.IToolInputComparisonFields>("Declared", new
            {
                TypeSchema = """{"type":"object","properties":{"cpu":{"type":"string"}}}""",
                Required = false,
                Description = (string?)null,
                Default = (string?)null
            })
        });

        var cut = Render<InputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, draft)
            .Add(builder => builder.BlueprintType, "Component")
            .Add(builder => builder.Declared, declared)
            .Add(builder => builder.DeclaredNote, "Declared by the module."));

        Assert.IsEmpty(cut.FindAll("input[aria-label='Name']"));
        Assert.IsEmpty(cut.FindAll("input[aria-label='Property name']"));
        Assert.DoesNotContain("Add property", cut.Markup);
        Assert.Contains("Declared by the module.", cut.Markup);
        Assert.IsNotEmpty(cut.FindAll("[aria-label='Description']"));

        cut.Find("[aria-label='Open cpu']").Click();

        Assert.IsNotEmpty(cut.FindAll("[aria-label='Who provides cpu']"));
        Assert.IsNotEmpty(cut.FindAll("input[aria-label='A value cpu may take']"), "a limit is the blueprint's, whoever owns the type");
    }

    // Why: a long object stays short when its properties are cards closed until opened, each head saying its name, its
    // type and whether it is required. One open at a time among siblings keeps the sheet to the one being edited, and a
    // property just added opens on its own, its name to be typed.
    [TestMethod]
    public void PropertyCards_OpenOneAtATime_AndOneAdded_OpensForItsName()
    {
        // Given
        Render<MudPopoverProvider>();
        var draft = new InputDraft
        {
            Name = "quota",
            Type = SchemaTypeDraft.From("""{"type":"object","properties":{"cpu":{"type":"string"},"pods":{"type":"integer"}}}""")
        };

        var cut = Render<InputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, draft)
            .Add(builder => builder.BlueprintType, "Component"));

        // Then: closed, each head says its type and whether it is required
        Assert.IsEmpty(cut.FindAll("[aria-label='Who provides cpu'], [aria-label='Who provides pods']"));
        Assert.HasCount(2, cut.FindAll("[aria-label='Whether cpu is required'], [aria-label='Whether pods is required']"));
        Assert.HasCount(2, cut.FindAll("[aria-label='The type of cpu'], [aria-label='The type of pods']"));

        // When
        cut.Find("[aria-label='Open cpu']").Click();
        cut.Find("[aria-label='Open pods']").Click();

        // Then: one open
        Assert.IsEmpty(cut.FindAll("[aria-label='Who provides cpu']"));
        Assert.IsNotEmpty(cut.FindAll("[aria-label='Who provides pods']"));

        // When
        cut.FindAll("button").First(button => button.TextContent.Contains("Add property", StringComparison.Ordinal)).Click();

        // Then
        Assert.IsEmpty(cut.FindAll("[aria-label='Who provides pods']"));
        Assert.IsNotEmpty(cut.FindAll("[aria-label='Close the new property']"));
    }

    // Why: allowed values were typed as one line of commas, where a value mistyped was found only at save. Each is a
    // chip now, added and taken away one at a time, and the draft still holds what the save sends.
    [TestMethod]
    public void AllowedValues_AreAddedAndRemovedOneAtATime()
    {
        // Given
        Render<MudPopoverProvider>();
        var draft = new InputDraft { Name = "tier", Type = SchemaTypeDraft.From("""{"type":"string"}""") };

        var cut = Render<InputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, draft)
            .Add(builder => builder.BlueprintType, "Component"));

        // When
        var field = cut.Find("input[aria-label='A value tier may take']");
        field.Input("small");
        field.KeyDown("Enter");
        cut.Find("input[aria-label='A value tier may take']").Input("medium");
        cut.FindAll("button").First(button => button.TextContent.Trim() == "Add").Click();

        // Then
        Assert.AreEqual("Enum=[\"small\",\"medium\"]", draft.LimitInputs().Select(limit => $"{limit.Keyword}={limit.Value}").Single());
    }

    // Why: a limit field writes into the draft the save sends. One the draft did not hold would be lost on save with
    // nothing said; one offered for true or false would be a field whose every value the server refuses.
    [TestMethod]
    public void ALimitTyped_IsSent_AndAKindThatTakesNone_OffersNoField()
    {
        Render<MudPopoverProvider>();
        var replicas = new InputDraft { Name = "replicas", Type = SchemaTypeDraft.From("""{"type":"integer"}""") };
        var enabled = new InputDraft { Name = "enabled", Type = SchemaTypeDraft.From("""{"type":"boolean"}""") };

        var cut = Render<InputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, replicas)
            .Add(builder => builder.BlueprintType, "Component"));
        var flag = Render<InputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, enabled)
            .Add(builder => builder.BlueprintType, "Component"));

        cut.Find("input[aria-label='The most value of replicas']").Input("20");

        Assert.AreEqual("Maximum=20", replicas.LimitInputs().Select(limit => $"{limit.Keyword}={limit.Value}").Single());
        Assert.IsEmpty(flag.FindAll("input[aria-label^='The most'], input[aria-label^='The values']"));
    }

    // Why: where the blueprint itself provides an input, the input is answered only once its answer is given, and the
    // sheet re-reads Problem() only when it is told. A fixed value and a reference were written to the draft without a
    // word, so Save stayed disabled on an answer the author had given (found in the AKS install test of 1.0.0-rc.1).
    [TestMethod]
    [DataRow(BindingDraft.Literal, "input[aria-label='Value']", "gold")]
    [DataRow(BindingDraft.Reference, "input[aria-label='Reference']", "environment.stage")]
    public void AnAnswerGiven_TellsTheSheet_WhereTheBlueprintProvidesTheInput(string shape, string field, string answer)
    {
        // Given
        Render<MudPopoverProvider>();
        var draft = new InputDraft { Name = "tier", Type = SchemaTypeDraft.From("""{"type":"string"}""") };
        draft.Whole.Provider = Lembos.Portal.Components.Shared.Contract.ContractPresentation.Blueprint;
        draft.Whole.Shape = shape;
        var changes = 0;

        var cut = Render<InputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, draft)
            .Add(builder => builder.BlueprintType, "Component")
            .Add(builder => builder.Changed, () => changes++));

        // When
        var input = cut.Find(field);
        input.Input(answer);
        input.Blur();

        // Then
        Assert.IsGreaterThan(0, changes);
        Assert.IsNull(draft.Problem());
    }

    // Why: who provides a place and what the blueprint answers there are one choice — a provider beside an answer
    // makes the answer a default. On two rows, the second label changed with the first and read as a second question;
    // side by side on the sheet's columns, the answer's shape is labelled for what it is beside a provider.
    [TestMethod]
    public void WhoProvidesAPlace_AndWhatTheBlueprintAnswers_AreChosenSideBySide()
    {
        Render<MudPopoverProvider>();
        var draft = new InputDraft { Name = "tier", Type = SchemaTypeDraft.From("""{"type":"string"}""") };
        draft.Whole.Provider = Lembos.Portal.Components.Shared.Contract.ContractPresentation.Spec;
        draft.Whole.Shape = BindingDraft.Reference;

        var cut = Render<InputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, draft)
            .Add(builder => builder.BlueprintType, "Component"));

        var provider = cut.Find("[aria-label='Who provides tier']");
        var line = provider.Closest("div[style*='grid-template-columns']")!;
        Assert.IsNotNull(line.QuerySelector("[aria-label='What the blueprint answers']"), "the provider and the answer's shape share the columns");
        Assert.Contains("Default", line.TextContent);
        Assert.DoesNotContain("Blueprint default", cut.Markup);
    }
}
