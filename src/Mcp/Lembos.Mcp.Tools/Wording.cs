using System.Text.RegularExpressions;
using HotChocolate.Language;

namespace Lembos.Mcp.Tools;

/// <summary>Plain words for a query the schema does not describe.</summary>
internal static partial class Wording
{
    /// <summary>"componentOverview" as "Component overview".</summary>
    public static string Sentence(string name)
    {
        var words = Words(name);
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    public static string DescriptionOf(FieldDefinitionNode query, AnswerShape answer)
    {
        var name = query.Name.Value;

        var required = query.Arguments.Where(PublicSchema.IsRequired).Select(argument => argument.Name.Value).ToList();

        return required switch
        {
            ["id"] => $"One {Words(name)} by its id.",
            ["name"] when name.EndsWith("ByName", StringComparison.Ordinal) =>
                $"One {Words(name[..^"ByName".Length])} by its name.",
            [] when answer is not AnswerShape.Item => $"The {Words(name)} this person may read.",
            [] => $"{Sentence(name)}.",
            _ => $"{Sentence(name)}, by {string.Join(" and ", required.Select(Words))}."
        };
    }

    private static string Words(string name) => Boundary().Replace(name, " ").ToLowerInvariant();

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex Boundary();
}
