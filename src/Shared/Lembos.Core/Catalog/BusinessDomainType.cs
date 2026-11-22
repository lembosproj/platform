namespace Lembos.Core.Catalog;

/// <summary>
/// Where a business domain sits in the organisational ladder. The numeric values are the ladder: lower is broader. A
/// parent must be strictly broader than its child, so <see cref="Capability"/> is a leaf and domains at the same level
/// cannot nest.
/// </summary>
public enum BusinessDomainType
{
    /// <summary>
    /// A broad area of the business, such as <c>ordering</c>, <c>logistics</c> or <c>payments</c>. It may parent
    /// capabilities.
    /// </summary>
    BusinessArea = 1,

    /// <summary>
    /// A specific capability within an area, such as <c>checkout</c> or <c>rider-dispatch</c>. It owns software
    /// systems, never child domains.
    /// </summary>
    Capability = 2
}
