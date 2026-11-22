using Lembos.Orchestrator.Application.Governance.Policies;

namespace Lembos.Orchestrator.GraphQL.Governance.Policies;

// A rule or condition of a policy version: an interface with a type per rule type, each with only its own fields, read
// with a fragment; written as @oneOf, one member per type (ADR009).

[InterfaceType<PolicyRuleModel>]
public static partial class PolicyRuleNode;

[ObjectType<PresenceRuleModel>]
public static partial class PresenceRuleNode;

[ObjectType<ComparisonRuleModel>]
public static partial class ComparisonRuleNode;

[ObjectType<MembershipRuleModel>]
public static partial class MembershipRuleNode;

[ObjectType<PatternRuleModel>]
public static partial class PatternRuleNode;

/// <summary>
/// A rule as input: <c>@oneOf</c>, one member per rule type. It is declared here because the Application layer
/// references no Hot Chocolate. The mapping there also refuses any other count of members.
/// </summary>
public sealed class PolicyRuleInputType : InputObjectType<PolicyRuleInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<PolicyRuleInput> descriptor) =>
        descriptor.OneOf();
}
