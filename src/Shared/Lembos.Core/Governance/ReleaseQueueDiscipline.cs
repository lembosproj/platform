namespace Lembos.Core.Governance;

/// <summary>
/// How a destination takes releases of one subject that arrive while another is deploying there. A promotion-time
/// policy sets it (ADR015).
/// </summary>
public enum ReleaseQueueDiscipline
{
    /// <summary>One at a time, and a newer release supersedes every one still waiting. The default.</summary>
    NewestWins = 1,

    /// <summary>One at a time, each waiting release in turn, oldest first.</summary>
    InOrder = 2,

    /// <summary>No queue. Releases of one subject deploy at the same time, for a subject that allows this.</summary>
    Alongside = 3
}
