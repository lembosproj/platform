
namespace Lembos.Core.Infrastructure;

/// <summary>
/// The two levels an environment is built at: its foundation (the landing zone), once for the environment, and each
/// slot on top of it (ADR005). Only an environment blueprint's version has levels. A component's or a resource's
/// version is built as one unit where it is placed, and what it holds is at no level.
/// </summary>
public enum EnvironmentLevel
{
    /// <summary>
    /// Once per environment, and shared by every slot built on it — the landing zone, such as a cluster that every slot
    /// deploys into. It reads nothing of any one slot.
    /// </summary>
    Foundation = 1,

    /// <summary>Once per slot, on top of the foundation — for example a namespace of its cluster.</summary>
    Slot = 2
}
