using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure;

/// <summary>
/// What Terraform accepts as the name of a provider or of an alias. It is defined once for a blueprint's requirements
/// and an environment's keys, because they name the same configurations.
/// </summary>
internal static class TerraformNames
{
    /// <summary>
    /// <paramref name="value"/> trimmed. It is refused where Terraform would refuse it, and <paramref name="what"/>
    /// names it in the message.
    /// </summary>
    public static string Checked(string? value, string what)
    {
        var trimmed = value?.Trim() ?? string.Empty;

        return trimmed.Length > 0 && trimmed.Length <= 64
               && char.IsLetter(trimmed[0]) && trimmed.All(c => char.IsLetterOrDigit(c) || c is '_' or '-')
            ? trimmed
            : throw new OrchestratorDomainException($"{what} is '{value}', which is not a Terraform name.");
    }
}
