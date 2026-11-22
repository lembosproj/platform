namespace Lembos.Core.Delivery;

/// <summary>Whether an environment may still be published into and realised from.</summary>
/// <remarks>
/// Whether an environment is usable is not here. One field could give only one answer for the whole environment, so it
/// is derived from the <c>SlotInstance</c>s, which can say which slot is failing.
/// </remarks>
public enum EnvironmentStatus
{
    Active = 1,

    /// <summary>Accepts no new versions and no new realisations. Existing instances keep running.</summary>
    Archived = 2
}
