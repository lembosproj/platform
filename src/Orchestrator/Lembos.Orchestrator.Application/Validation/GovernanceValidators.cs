using FluentValidation;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Application.Governance.Policies;

namespace Lembos.Orchestrator.Application.Validation;

public sealed class CreatePolicyCommandValidator : AbstractValidator<CreatePolicyCommand>
{
    public CreatePolicyCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.Category).NotEmpty();
    }
}

public sealed class RenamePolicyCommandValidator : AbstractValidator<RenamePolicyCommand>
{
    public RenamePolicyCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

/// <summary>
/// Shared by draft and publish, because a version's shape has to be valid either way. A rule that fails only at publish
/// time would let an invalid draft stay in review and look acceptable.
/// </summary>
internal static class PolicyVersionRules
{
    private static readonly IReadOnlyList<PolicyRuleInput> EmptyRules = new List<PolicyRuleInput>();

    internal static void Apply<T>(
        AbstractValidator<T> validator,
        Func<T, Guid> id,
        Func<T, string> versionTag,
        Func<T, string> enforcement,
        Func<T, string> phase,
        Func<T, IReadOnlyList<PolicyRuleInput>?> rules)
    {
        validator.RuleFor(command => id(command)).RequiredId().WithName("Id");
        validator.RuleFor(command => versionTag(command)).NotEmpty().MaximumLength(64).WithName("VersionTag");
        validator.RuleFor(command => enforcement(command)).NotEmpty().WithName("Enforcement");
        validator.RuleFor(command => phase(command)).NotEmpty().WithName("EvaluationPhase");

        // Whether a version asks for anything at all — rules, an evaluator, approvers or a release queue — is the
        // aggregate's to say. Restated here it drifted: an approval-only version, which the seeded production guard
        // is, was refused before the aggregate could accept it.

        validator.RuleForEach(command => rules(command) ?? EmptyRules)
            .SetValidator(new PolicyRuleShape())
            .WithName("Rules");
    }
}

public sealed class DraftPolicyVersionCommandValidator : AbstractValidator<DraftPolicyVersionCommand>
{
    public DraftPolicyVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
        RuleFor(command => command.Description).MaximumLength(2000);
    }
}

// ── A policy draft, section by section ──

public sealed class SetPolicyDraftEnforcementCommandValidator : AbstractValidator<SetPolicyDraftEnforcementCommand>
{
    public SetPolicyDraftEnforcementCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Enforcement).NotEmpty();
        RuleFor(command => command.EvaluationPhase).NotEmpty();
    }
}

public sealed class SetPolicyDraftConditionsCommandValidator : AbstractValidator<SetPolicyDraftConditionsCommand>
{
    public SetPolicyDraftConditionsCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleForEach(command => command.Conditions).SetValidator(new PolicyRuleShape());
    }
}

public sealed class SetPolicyDraftRulesCommandValidator : AbstractValidator<SetPolicyDraftRulesCommand>
{
    public SetPolicyDraftRulesCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleForEach(command => command.Rules).SetValidator(new PolicyRuleShape());
    }
}

public sealed class SetPolicyDraftApprovalCommandValidator : AbstractValidator<SetPolicyDraftApprovalCommand>
{
    public SetPolicyDraftApprovalCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

public sealed class SetPolicyDraftReleaseQueueCommandValidator : AbstractValidator<SetPolicyDraftReleaseQueueCommand>
{
    public SetPolicyDraftReleaseQueueCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

public sealed class SetPolicyDraftNotesCommandValidator : AbstractValidator<SetPolicyDraftNotesCommand>
{
    public SetPolicyDraftNotesCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Description).MaximumLength(2000);
    }
}

public sealed class RenamePolicyDraftCommandValidator : AbstractValidator<RenamePolicyDraftCommand>
{
    public RenamePolicyDraftCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
    }
}

public sealed class DiscardPolicyDraftCommandValidator : AbstractValidator<DiscardPolicyDraftCommand>
{
    public DiscardPolicyDraftCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

/// <summary>
/// Checks that a rule or condition names a fact and gives what its type compares. The aggregate decides whether they
/// fit: the fact, the comparison and the values it may take. The mapping checks that exactly one type is given.
/// </summary>
public sealed class PolicyRuleShape : AbstractValidator<PolicyRuleInput>
{
    public PolicyRuleShape()
    {
        When(rule => rule.Presence is not null, () =>
            RuleFor(rule => rule.Presence!.Fact).NotEmpty().WithName("Fact"));

        When(rule => rule.Comparison is not null, () =>
        {
            RuleFor(rule => rule.Comparison!.Fact).NotEmpty().WithName("Fact");
            RuleFor(rule => rule.Comparison!.Comparison).NotEmpty().WithName("Comparison");
            RuleFor(rule => rule.Comparison!.Value).NotEmpty().MaximumLength(1000).WithName("Value");
        });

        When(rule => rule.Membership is not null, () =>
        {
            RuleFor(rule => rule.Membership!.Fact).NotEmpty().WithName("Fact");
            RuleFor(rule => rule.Membership!.Values).NotEmpty().WithName("Values");
        });

        When(rule => rule.Pattern is not null, () =>
        {
            RuleFor(rule => rule.Pattern!.Fact).NotEmpty().WithName("Fact");
            RuleFor(rule => rule.Pattern!.Pattern).NotEmpty().MaximumLength(1000).WithName("Pattern");
        });
    }
}

public sealed class PublishPolicyVersionCommandValidator : AbstractValidator<PublishPolicyVersionCommand>
{
    public PublishPolicyVersionCommandValidator() =>
        PolicyVersionRules.Apply(this,
            command => command.Id, command => command.VersionTag, command => command.Enforcement,
            command => command.EvaluationPhase, command => command.Rules);
}

public sealed class SuspendPolicyCommandValidator : AbstractValidator<SuspendPolicyCommand>
{
    public SuspendPolicyCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        // A suspended guardrail stops enforcing, so the reason is what tells the next person whether that
        // was deliberate or forgotten.
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class ArchivePolicyCommandValidator : AbstractValidator<ArchivePolicyCommand>
{
    public ArchivePolicyCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class ListPoliciesQueryValidator : AbstractValidator<ListPoliciesQuery>
{
    public ListPoliciesQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}


public sealed class ListAuditLogQueryValidator : AbstractValidator<ListAuditLogQuery>
{
    public ListAuditLogQueryValidator()
    {
        this.PagingRules(query => query.Page, query => query.PageSize);
        // An inverted range silently returns nothing, which reads as "no activity" rather than as a bad query.
        RuleFor(query => query)
            .Must(query => query.From is null || query.To is null || query.From <= query.To)
            .WithName("From")
            .WithMessage("'From' must not be later than 'To'.");
    }
}

public sealed class ListAuditEventCountsQueryValidator : AbstractValidator<ListAuditEventCountsQuery>
{
    public ListAuditEventCountsQueryValidator() =>
        RuleFor(query => query)
            .Must(query => query.From is null || query.To is null || query.From <= query.To)
            .WithName("From")
            .WithMessage("'From' must not be later than 'To'.");
}

public sealed class ListAuditEntriesPastRetentionQueryValidator : AbstractValidator<ListAuditEntriesPastRetentionQuery>
{
    public ListAuditEntriesPastRetentionQueryValidator() =>
        RuleFor(query => query.Take).InclusiveBetween(1, AuditRetention.MaxBatch);
}

public sealed class RemoveAuditEntriesPastRetentionCommandValidator
    : AbstractValidator<RemoveAuditEntriesPastRetentionCommand>
{
    public RemoveAuditEntriesPastRetentionCommandValidator()
    {
        RuleFor(command => command.EntryIds)
            .NotNull()
            .Must(ids => ids.Count <= AuditRetention.MaxBatch)
            .WithMessage($"A batch removes at most {AuditRetention.MaxBatch} entries.");
        RuleForEach(command => command.EntryIds).RequiredId();
    }
}
