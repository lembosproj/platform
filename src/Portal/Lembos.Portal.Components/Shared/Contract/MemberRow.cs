using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>A member of an input, by its path below the input, such as <c>annotations</c> in <c>ingress</c>.</summary>
public sealed record MemberRow(IInputDefinitionFields Input, string Path)
{
    /// <summary>Its full name, as a value or a rule names it: <c>ingress.annotations</c>.</summary>
    public string Name => $"{Input.Name}.{Path}";
}
