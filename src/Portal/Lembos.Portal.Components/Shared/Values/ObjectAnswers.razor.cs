using Lembos.Portal.Components.Shared.Schema;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Values;

public partial class ObjectAnswers : ComponentBase
{
    /// <summary>Whether every required member that this side sets is answered or already has a value.</summary>
    public static bool AreAnswered(JsonSchemaNode schema, IReadOnlyDictionary<string, Answer> answers, Func<string, Standing>? standingOf) =>
        schema.Properties.All(member =>
            !schema.IsRequired(member.Key)
            || answers.TryGetValue(member.Key, out var answer) && answer.IsSet
            || standingOf?.Invoke(member.Key) is { Json: not null } or { Text: not null });
}
