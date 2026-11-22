using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// How a value that checks its own rules words a refusal. The value writes a sentence of its own, and its holder puts
/// in front what the value was for: <c>'replicas': the literal is not JSON</c>.
/// </summary>
/// <remarks>
/// A value also checks itself when it is read back from storage, where nothing names it. So the holder that knows the
/// name adds it: a domain factory, or the mapping that builds a value from the wire.
/// </remarks>
public static class RefusalWording
{
    /// <summary>
    /// The value that <paramref name="make"/> makes. A refusal from its rules is thrown again with
    /// <paramref name="subject"/> in front.
    /// </summary>
    public static T For<T>(string subject, Func<T> make)
    {
        try
        {
            return make();
        }
        catch (OrchestratorDomainException refused)
        {
            // The refusal is a sentence of its own; after the subject, the sentence reads on from it.
            var problem = refused.Message;
            throw new OrchestratorDomainException($"{subject}: {char.ToLowerInvariant(problem[0])}{problem[1..]}", refused);
        }
    }

    /// <summary>A phrase from the vocabulary, written to follow a subject, turned into a sentence of its own.</summary>
    internal static string Sentence(string phrase) => $"{char.ToUpperInvariant(phrase[0])}{phrase[1..]}.";
}
