namespace Lembos.Core.Delivery;

public enum InstanceSpecType
{
    Component = 1,

    /// <summary>Something provisioned rather than deployed — a database, a cache, a queue.</summary>
    Resource = 2
}
