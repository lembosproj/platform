namespace Lembos.Core.Infrastructure;

/// <summary>
/// What type of building block a blueprint provisions. Every consumer matches on it, so nothing that resolves a
/// component's needs picks a blueprint meant for an environment.
/// </summary>
public enum BlueprintType
{
    /// <summary>Deploys a Component — a chart, a manifest set, a serverless package.</summary>
    Component = 1,

    /// <summary>Provisions a Resource — a database, cache, queue, bucket.</summary>
    Resource = 2,

    /// <summary>
    /// Provisions the shared infrastructure that an Environment or one of its Slots needs before anything can be
    /// deployed into it — a namespace, a VPC, a cluster. It is a separate type because this infrastructure belongs to
    /// no product team.
    /// </summary>
    Environment = 3
}
