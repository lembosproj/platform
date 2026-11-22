namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>How a <see cref="ValueExpression"/> gives its value. Each member has a record type of its own.</summary>
public enum ValueExpressionType
{
    Literal = 1,

    Reference = 2,

    Template = 3,

    Derivation = 4,

    Secret = 5
}
