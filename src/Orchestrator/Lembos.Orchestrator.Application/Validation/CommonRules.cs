using FluentValidation;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Validation;

/// <summary>
/// Rules shared across requests, so a paging ceiling or a name shape is defined once.
/// </summary>
/// <remarks>
/// These validate <em>shape</em> only. The mapping layer checks whether a value is a member of a closed set, because it
/// owns those vocabularies and can name the accepted values in its message. Repeating that check here would leave two
/// places to update when a set grows.
/// </remarks>
public static class CommonRules
{
    public static IRuleBuilderOptions<T, string> QualifiedName<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty()
            .MaximumLength(128)
            .Must(value => Domain.SeedWork.QualifiedName.TryParse(value, out _))
            .WithMessage("'{PropertyName}' must be 'namespace/name' or 'name', lowercase alphanumerics and hyphens.");

    public static IRuleBuilderOptions<T, Guid> RequiredId<T>(this IRuleBuilder<T, Guid> rule) =>
        rule.NotEqual(Guid.Empty).WithMessage("'{PropertyName}' is required.");

    public static IRuleBuilderOptions<T, string> PlainName<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MaximumLength(200);

    public static void PagingRules<T>(this AbstractValidator<T> validator, Func<T, int> page, Func<T, int> pageSize)
    {
        validator.RuleFor(request => page(request))
            .GreaterThanOrEqualTo(1).WithName("Page");
        validator.RuleFor(request => pageSize(request))
            .InclusiveBetween(1, Paging.MaxPageSize).WithName("PageSize");
    }
}
