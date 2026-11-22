using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Workspace.Specs.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>What an entry gate on a version's path asks, as its sheet lists it (ADR015).</summary>
[TestClass]
public sealed class SpecEntryGateTests : PortalTestContext
{
    // Why: the sheet says what holds and what each policy asks in the server's words, so nothing here decides what a
    // policy asks; a policy that refuses every release is marked so, apart from one that only asks.
    [TestMethod]
    public async Task TheSheet_SaysWhatHoldsAndWhatEachPolicyAsks()
    {
        // Given
        Render<MudPopoverProvider>();
        var provider = Render<MudDialogProvider>();
        var dialogs = Services.GetRequiredService<IDialogService>();
        var gate = Stub.Of<IEntryGateFields>(new
        {
            EnvironmentId = Guid.CreateVersion7(),
            AsksAnything = true,
            Holds = true,
            Frozen = "Releases into northwind/prod are frozen — quarter-end close.",
            Policies = Stub.ListFor<IEntryGateFields>(
                nameof(IEntryGateFields.Policies),
                new
                {
                    PolicyId = Guid.CreateVersion7(),
                    PolicyName = "lembos/into-production",
                    VersionTag = "1",
                    Refuses = false,
                    Asks = (IReadOnlyList<string>)["Asks 1 person in Checkout Squad or a group above it to agree.", "Checks each build: artifact.is-signed Equals true."]
                },
                new
                {
                    PolicyId = Guid.CreateVersion7(),
                    PolicyName = "lembos/helm-only",
                    VersionTag = "2",
                    Refuses = true,
                    Asks = (IReadOnlyList<string>)["Refuses every release here, as it cannot be decided."]
                })
        });

        // When
        await provider.InvokeAsync(() => dialogs.ShowAsync<SpecEntryGate>("Into northwind/prod",
            new DialogParameters<SpecEntryGate>
            {
                { sheet => sheet.Gate, gate },
                { sheet => sheet.EnvironmentName, "northwind/prod" }
            }));

        // Then
        provider.WaitForAssertion(() => Assert.HasCount(2, provider.FindAll(".gate-policy")));
        Assert.Contains("quarter-end close", provider.Find(".mud-alert").TextContent);
        Assert.AreSequenceEqual(
            ["Asks 1 person in Checkout Squad or a group above it to agree.", "Checks each build: artifact.is-signed Equals true."],
            [.. provider.FindAll(".gate-policy")[0].QuerySelectorAll("li").Select(item => item.TextContent.Trim())]);
        Assert.IsNull(provider.FindAll(".gate-policy")[0].QuerySelector(".mud-chip"));
        Assert.Contains("refuses", provider.FindAll(".gate-policy")[1].QuerySelector(".mud-chip")?.TextContent ?? "");
    }
}
