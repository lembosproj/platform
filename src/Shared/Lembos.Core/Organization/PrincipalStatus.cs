namespace Lembos.Core.Organization;

/// <remarks>
/// One enum for both principal types. <see cref="Invited"/> applies only to a person, because a machine has nobody to
/// accept for it. A guard enforces this, because table-per-hierarchy stores both types in one column.
/// </remarks>
public enum PrincipalStatus
{
    Invited = 1,
    Active = 2,
    Archived = 3
}
