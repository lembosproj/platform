using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The sheet for one rule of what a draft's drift check does not count, in its tool's words: it sends the draft's whole
/// list, with this rule in it in place of what it was, as the list the tool takes.
/// </summary>
[TestClass]
public sealed class EditDriftIgnoreTests : PortalTestContext
{
    private static readonly Guid BlueprintId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000c1");
    private static readonly Guid VersionId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000c2");

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private async Task OpenAsync(BlueprintToolType tool, IReadOnlyList<EditDriftIgnore.Rule> rules, string? opened)
    {
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();

        var dialogs = Services.GetRequiredService<IDialogService>();

        await _dialogs.InvokeAsync(() => dialogs.ShowAsync<EditDriftIgnore>(
            "Leave out",
            new DialogParameters<EditDriftIgnore>
            {
                { sheet => sheet.BlueprintId, BlueprintId },
                { sheet => sheet.VersionId, VersionId },
                { sheet => sheet.Tool, tool },
                { sheet => sheet.Ignores, rules },
                { sheet => sheet.Opened, opened }
            }));

        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("textarea")));
    }

    private Task OpenChartAsync(string? opened) =>
        OpenAsync(
            BlueprintToolType.Helm,
            [new("Deployment", null, ["/spec/replicas"]), new("ConfigMap", "settings", ["/data/build"])],
            opened);

    private async Task SaveAsync() =>
        await _dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Save").ClickAsync(new MouseEventArgs());

    private SetBlueprintDraftDriftIgnoresInput SentInput()
    {
        _dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<SetBlueprintDraftDriftIgnoresInput>()));
        return Sent.OfType<SetBlueprintDraftDriftIgnoresInput>().Single();
    }

    // Why: the server takes the list whole, in place of the draft's. A sheet that sent only its own rule would drop every
    // other one the author had written.
    [TestMethod]
    public async Task SavingARule_SendsEveryOtherRuleWithIt_ChangedInPlace()
    {
        // Given
        await OpenChartAsync("Deployment");

        // When
        await _dialogs.Find("textarea").InputAsync(new ChangeEventArgs { Value = "/spec/replicas\n\n /spec/template/metadata/annotations " });
        await SaveAsync();

        // Then
        var sent = SentInput();
        Assert.AreEqual(VersionId, sent.VersionId);
        Assert.IsNull(sent.Ignores.Resources);
        Assert.AreSequenceEqual(["ConfigMap", "Deployment"], sent.Ignores.Objects!.Select(rule => rule.Kind).ToList());
        Assert.AreSequenceEqual(["/spec/replicas", "/spec/template/metadata/annotations"], sent.Ignores.Objects![1].Paths.ToList());
        Assert.IsNull(sent.Ignores.Objects[1].Name);
    }

    // Why: a new rule is added to the list, never put over another; and it has nothing to remove.
    [TestMethod]
    public async Task ANewRule_IsAddedToTheList_AndOffersNoRemove()
    {
        // Given
        await OpenChartAsync(opened: null);

        // When
        var fields = _dialogs.FindAll("input");
        await fields[0].InputAsync(new ChangeEventArgs { Value = "Service" });
        await fields[1].InputAsync(new ChangeEventArgs { Value = "web" });
        await _dialogs.Find("textarea").InputAsync(new ChangeEventArgs { Value = "/spec/clusterIP" });
        await SaveAsync();

        // Then
        Assert.IsFalse(_dialogs.FindAll("button").Any(button => button.TextContent.Trim() == "Remove"));
        var sent = SentInput();
        Assert.HasCount(3, sent.Ignores.Objects!);
        Assert.AreEqual("web", sent.Ignores.Objects![2].Name);
    }

    // Why: a module's rules are said in its words — a resource type, an address, attributes — and go to the server as a
    // module's list. Sent as a chart's, the server would refuse them; labelled as a chart's, an author would write a
    // JSON pointer that matches no attribute.
    [TestMethod]
    public async Task AModulesRule_IsWrittenInItsWords_AndSentAsItsResources()
    {
        // Given
        await OpenAsync(
            BlueprintToolType.Terraform,
            [new("aws_autoscaling_group", null, ["desired_capacity"]), new("aws_s3_bucket", "aws_s3_bucket.logs", ["tags_all"])],
            "aws_s3_bucket.logs");

        var words = _dialogs.Markup;

        // When
        await _dialogs.Find("textarea").InputAsync(new ChangeEventArgs { Value = "tags_all[\"team\"]" });
        await SaveAsync();

        // Then
        Assert.Contains("Resource type", words);
        Assert.Contains("ignore_changes", words);
        var sent = SentInput();
        Assert.IsNull(sent.Ignores.Objects);
        Assert.AreSequenceEqual(["aws_autoscaling_group", "aws_s3_bucket"], sent.Ignores.Resources!.Select(rule => rule.Type).ToList());
        Assert.AreEqual("aws_s3_bucket.logs", sent.Ignores.Resources![1].Address);
        Assert.AreSequenceEqual(["tags_all[\"team\"]"], sent.Ignores.Resources[1].Attributes.ToList());
    }
}
