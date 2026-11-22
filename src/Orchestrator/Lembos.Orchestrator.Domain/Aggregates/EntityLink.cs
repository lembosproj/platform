using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates;

public class EntityLink(string url, string? title, string? icon, string? type)
    : ValueObject
{
    public string Url { get; private set; } = url;
    public string? Title { get; private set; } = title;
    public string? Icon { get; private set; } = icon;
    public string? Type { get; private set; } = type;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Url;
        yield return Title;
        yield return Icon;
        yield return Type;
    }
}
