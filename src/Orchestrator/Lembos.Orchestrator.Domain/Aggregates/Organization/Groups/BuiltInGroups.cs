namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;

/// <summary>
/// The one group the platform ships with. It owns what the platform seeds for itself, because every owned aggregate
/// points at a Group through a restricted foreign key.
/// </summary>
public static class BuiltInGroups
{
    /// <summary>
    /// In the same low range as the built-in roles and principals, so a seeded id is easy to recognise and can never
    /// collide with a generated one.
    /// </summary>
    public static readonly Guid PlatformGroupId = Guid.Parse("00000000-0000-0000-0000-000000000600");

    public const string PlatformGroupName = "Platform";

    public const string PlatformGroupDescription =
        "Owns what the platform seeds for itself: the built-in guardrails and the default placement rule. "
        + "Add the people who run the platform here.";
}
