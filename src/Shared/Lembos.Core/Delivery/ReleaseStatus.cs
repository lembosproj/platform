namespace Lembos.Core.Delivery;

public enum ReleaseStatus
{
    /// <summary>Its contents are still being assembled. It cannot be promoted yet.</summary>
    Draft = 1,

    /// <summary>Its contents are frozen. It can be promoted, and it can no longer change.</summary>
    Ready = 2,

    /// <summary>Reached production.</summary>
    Released = 3,

    /// <summary>Abandoned before reaching production.</summary>
    Abandoned = 4
}
