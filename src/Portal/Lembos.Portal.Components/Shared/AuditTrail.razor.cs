using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class AuditTrail
{
    [Parameter, EditorRequired] public Guid EntityId { get; set; }

    /// <summary>
    /// Set it to widen the trail to everything delivered for the entity: its specs, runs, workflows and runtime
    /// instances. Each of these is an aggregate that writes its own entries. The value is the type as the entity's
    /// reference carries it: <c>component</c>, <c>resource</c>, <c>environment</c>. Null asks for the one entity only.
    /// </summary>
    [Parameter] public string? SubjectType { get; set; }
}
