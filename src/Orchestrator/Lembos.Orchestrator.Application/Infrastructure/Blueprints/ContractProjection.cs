using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

/// <summary>
/// Maps a level's rows to what an editor reads. The rows can be stored, or only checked from a contract document.
/// </summary>
public static class ContractProjection
{
    public static InputDefinitionDto Input(InputDefinition input) => new(
        input.Name,
        input.TypeSchema,
        input.Required,
        input.Description,
        input.DeclaredDefault,
        [.. input.Providers.Select(provider => provider.ToString())],
        [.. input.Bindings.Select(Binding)],
        input.Value?.ToString(),
        [.. input.EnvironmentBoundPaths()
            .Select(bound => new EnvironmentBoundPathDto(bound.Path, bound.Reference.ToString()))],
        [.. input.Limits.Select(limit => new InputLimitDto(limit.Path, limit.Keyword.ToString(), limit.Word, limit.Value))],
        input.CheckedTypeSchema);

    public static OutputDefinitionDto Output(OutputDefinition output) =>
        new(output.Name, output.TypeSchema, output.Description, OutputSourceProjection.Model(output.Source));

    private static InputBindingDto Binding(InputBinding binding) => new(
        binding.Path,
        binding.Provider?.ToString(),
        binding.Expression is { } expression ? ValueExpressionProjection.Model(expression) : null);
}
