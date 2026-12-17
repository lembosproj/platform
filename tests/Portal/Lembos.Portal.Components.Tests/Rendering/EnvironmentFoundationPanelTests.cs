using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The foundation's card on the environment's Overview: its lifecycle, health, whether it is up to date and what stands, read off its own
/// instance rather than any slot's.
/// </summary>
[TestClass]
public class EnvironmentFoundationPanelTests : PortalTestContext
{
    private static readonly Guid VersionId = Guid.CreateVersion7();

    private static readonly IReadOnlyList<IEnvironmentVersionDetail> Versions =
        [Stub.Of<IEnvironmentVersionDetail>(new { Id = VersionId, VersionTag = "1.4.0" })];

    private static readonly Guid EnvironmentId = Guid.CreateVersion7();
    private static readonly Guid StoppedWorkflowId = Guid.CreateVersion7();

    private static IFoundationInstanceFields Foundation(
        InstanceLifecycle lifecycle,
        HealthStatus health = HealthStatus.Unknown,
        bool outOfDate = false,
        DateTimeOffset? deployedAt = null,
        StandingStatus standing = StandingStatus.NotBuilt) =>
        Stub.Of<IFoundationInstanceFields>(new
        {
            Id = Guid.CreateVersion7(),
            Lifecycle = lifecycle,
            Standing = Stub.For<IFoundationInstanceFields>(nameof(IFoundationInstanceFields.Standing), new
            {
                Status = standing,
                Work = standing == StandingStatus.PartlyBuilt
                    ? Stub.For<IInstanceStandingFields>(nameof(IInstanceStandingFields.Work), new { WorkflowId = StoppedWorkflowId })
                    : null
            }),
            IsOutOfDate = outOfDate,
            ObservedAt = deployedAt,
            Observed = Stub.For<IFoundationInstanceFields>(nameof(IFoundationInstanceFields.Observed), new { Health = health }),
            Deployment = deployedAt is { } at
                ? Stub.For<IFoundationInstanceFields>(
                    nameof(IFoundationInstanceFields.Deployment), new { DeployedAt = at, EnvironmentVersionId = (Guid?)VersionId })
                : null
        });

    private IRenderedComponent<EnvironmentFoundationPanel> Panel(IFoundationInstanceFields? foundation) =>
        Render<EnvironmentFoundationPanel>(parameters => parameters
            .Add(panel => panel.Foundation, foundation)
            .Add(panel => panel.EnvironmentId, EnvironmentId)
            .Add(panel => panel.Versions, Versions)
            .Add(panel => panel.VersionHref, tag => $"/platform/environments/x?tab=versions&version={tag}"));

    /// <summary>One fact's value as it reads, its whitespace collapsed.</summary>
    private static string Fact(IRenderedComponent<EnvironmentFoundationPanel> panel, string name) =>
        string.Join(' ', panel.FindAll("dt").Single(term => term.TextContent.Trim() == name)
            .NextElementSibling!.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Why: a pending foundation has nothing to match yet; reading "matches what was asked for" or a deployment date
    // would say the landing zone stands when nothing does.
    [TestMethod]
    public void APendingFoundation_SaysNothingStandsYet()
    {
        var panel = Panel(Foundation(InstanceLifecycle.Pending));

        Assert.AreEqual("Pending", Fact(panel, "Lifecycle"));
        Assert.AreEqual("Unknown", Fact(panel, "Health"));
        Assert.AreEqual("Nothing stands yet to compare.", Fact(panel, "Applied"));
        Assert.AreEqual("Nothing stands yet.", Fact(panel, "Deployed"));
        Assert.IsEmpty(panel.FindAll(".mud-warning-text"));
    }

    // Why: what stands is named by the version it came from, by tag and linked to it — the id the deployment carries
    // means nothing to a reader.
    [TestMethod]
    public void ALiveFoundation_SaysWhenItWasDeployedAndFromWhichVersion()
    {
        var panel = Panel(Foundation(InstanceLifecycle.Live, HealthStatus.Healthy, deployedAt: DateTimeOffset.UtcNow.AddHours(-3)));

        Assert.AreEqual("Live", Fact(panel, "Lifecycle"));
        Assert.StartsWith("Healthy", Fact(panel, "Health"));
        Assert.AreEqual("Up to date: matches what was asked for.", Fact(panel, "Applied"));
        Assert.EndsWith("from 1.4.0", Fact(panel, "Deployed"));
        Assert.AreEqual("/platform/environments/x?tab=versions&version=1.4.0",
            panel.Find("a.mud-link").GetAttribute("href"));
        Assert.IsEmpty(panel.FindAll(".mud-warning-text"));
    }

    // Why: a slot is no longer out of date with its foundation, so this card is the one place the foundation's is said;
    // it must name the foundation, as information rather than a warning — a build changes it, nothing failed — and say
    // it apart from health, which can be fine beside it.
    [TestMethod]
    public void AnOutOfDateFoundation_SaysSoNamingTheFoundation()
    {
        var panel = Panel(Foundation(InstanceLifecycle.Live, HealthStatus.Healthy, outOfDate: true, deployedAt: DateTimeOffset.UtcNow.AddDays(-2)));

        Assert.AreEqual("Out of date: the foundation is not what the version in force asks for.",
            panel.Find(".mud-info-text").TextContent.Trim());
        Assert.IsEmpty(panel.FindAll(".mud-warning-text"));
        Assert.StartsWith("Healthy", Fact(panel, "Health"));
    }

    // Why: the field is null until the environment is first realised; the card must still say so rather than vanish
    // and leave the slots reading as if they stood on nothing.
    [TestMethod]
    public void NoFoundationYet_SaysTheEnvironmentHasNotBeenRealised()
    {
        var panel = Panel(null);

        Assert.Contains("Nothing stands yet: the environment has not been realised.", panel.Markup);
        Assert.IsEmpty(panel.FindAll("dt"));
    }

    // Why: a rebuild failed at apply after making 31 resources, and the foundation read "Nothing stands yet" though part
    // of the landing zone stood. The server says it is partly built; the card says so and leads to the build that stopped.
    [TestMethod]
    public void APartlyBuiltFoundation_SaysPartOfItStands_AndLeadsToTheBuild()
    {
        var panel = Panel(Foundation(InstanceLifecycle.Pending, standing: StandingStatus.PartlyBuilt));

        StringAssert.StartsWith(Fact(panel, "Applied"), "Partly built: its last build stopped after it began to apply");
        Assert.AreEqual("No build finished.", Fact(panel, "Deployed"));
        Assert.EndsWith(EnvironmentLinks.Workflow(EnvironmentId, StoppedWorkflowId), panel.Find("dd a").GetAttribute("href")!);
    }
}
