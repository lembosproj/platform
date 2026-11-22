using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// What a deployment left standing, as an instance's What stands draws it before any drift check: each resource or
/// object a panel, as a drift check's are, what the deployment changed first.
/// </summary>
[TestClass]
public sealed class StandingReportTests : PortalTestContext
{
    private static IStandingResourceFields Resource(string address, string? values, ChangeAction? action, params string[] sensitive) =>
        Stub.Of<IStandingResourceFields>(new
        {
            Address = address,
            Values = values,
            Sensitive = (IReadOnlyList<string>)sensitive,
            Action = action,
            Kubernetes = (IKubernetesObjectFields?)null
        });

    // Why: a reader comes to What stands to see what the deployment changed, so that comes first, marked, and the summary
    // says how much stands; only the first panel opens, so a large module draws one editor.
    [TestMethod]
    public void WhatTheDeploymentChanged_IsListedFirstAndMarked_AndOnlyTheFirstOpens()
    {
        // Given
        IReadOnlyList<IStandingResourceFields> resources =
        [
            Resource("aws_a_first.this", """{"enabled":true}""", null),
            Resource("aws_s3_bucket.logs", """{"bucket":"logs"}""", ChangeAction.Create),
            Resource("aws_db_instance.main", """{"engine":"postgres"}""", ChangeAction.Update, "password")
        ];

        // When
        Render<MudPopoverProvider>();
        var cut = Render<StandingReport>(parameters => parameters
            .Add(report => report.Resources, resources)
            .Add(report => report.Omitted, 1));

        // Then
        var heads = cut.FindAll(".resource-panel-head").Select(head => head.TextContent.Trim()).ToList();
        Assert.HasCount(3, heads);
        Assert.Contains("aws_db_instance.main", heads[0]);
        Assert.EndsWith("updated", heads[0]);
        Assert.EndsWith("created", heads[1]);
        Assert.AreEqual("aws_a_first.this", heads[2]);
        Assert.Contains("The state holds 4 resources. The deployment created 1 and updated 1.", cut.Markup);
        Assert.Contains("And 1 more", cut.Markup);

        var shown = cut.FindAll(".code-body").Select(body => body.TextContent).ToList();
        Assert.HasCount(1, shown);
        Assert.MatchesRegex(@"engine\s+= ""postgres""", shown[0]);
        Assert.MatchesRegex(@"password\s+= \(sensitive value\)", shown[0]);
    }

    // Why: a deployment that found everything already as asked changed nothing, and the page says so rather than leaving
    // the reader to look for a mark; a chart's release holds objects, named as such.
    [TestMethod]
    public void ADeploymentThatChangedNothing_SaysSo_AndAChartsObjectsAreNamedSo()
    {
        // Given
        IReadOnlyList<IStandingResourceFields> resources = [Resource("shop/Service/web", """{"kind":"Service"}""", null)];

        // When
        Render<MudPopoverProvider>();
        var cut = Render<StandingReport>(parameters => parameters
            .Add(report => report.Resources, resources)
            .Add(report => report.Chart, true));

        // Then
        Assert.Contains("The release holds 1 object. The deployment changed none of them.", cut.Markup);
        Assert.IsEmpty(cut.FindAll(".resource-mark"));
    }
}
