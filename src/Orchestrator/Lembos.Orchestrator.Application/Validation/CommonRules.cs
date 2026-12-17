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

    /// <remarks>
    /// Named for what it refers to, without its "Id": "'Owner' is required.", not "'Owner Id' is required.". The Portal
    /// shows a refusal as it comes, under a field labelled for the thing, never for its id. The refusal is still keyed
    /// by the property, which is what binds it to that field.
    /// </remarks>
    public static IRuleBuilderOptions<T, Guid> RequiredId<T>(this IRuleBuilder<T, Guid> rule) =>
        rule.NotEqual(Guid.Empty)
            .WithMessage("'{PropertyName}' is required.")
            .Configure(validation => validation.SetDisplayName(WithoutId(validation.PropertyName)));

    /// <summary><c>SoftwareSystemId</c> as "Software system": its words, in sentence case, without the trailing "Id".</summary>
    internal static string WithoutId(string propertyName)
    {
        var name = propertyName.EndsWith("Id", StringComparison.Ordinal) && propertyName.Length > 2
            ? propertyName[..^2]
            : propertyName;

        var words = System.Text.RegularExpressions.Regex.Split(name, "(?<=[a-z0-9])(?=[A-Z])");
        return string.Join(' ', words.Select((word, index) => index == 0 ? word : word.ToLowerInvariant()));
    }

    public static IRuleBuilderOptions<T, string> PlainName<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MaximumLength(200);
}
