using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

// In the aggregate's own namespace, so every test that already sees Blueprint sees this without a using.
namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Inputs and outputs written the short way, for tests about what a contract does rather than how it is
/// written.
/// </summary>
internal static class Declare
{
    /// <summary>An input the blueprint reads from one name, closed to everyone else.</summary>
    public static InputDeclaration Reads(string name, string reference, InputProvider? provider = null) =>
        new(name, Bindings: [InputBinding.Read(string.Empty, reference).WithProvider(provider)]);

    public static InputDeclaration Templated(string name, string template) =>
        new(name, Bindings: [InputBinding.FromTemplate(string.Empty, template)]);

    public static InputDeclaration Derived(string name, string derivation) =>
        new(name, Bindings: [InputBinding.FromDerivation(string.Empty, derivation)]);

    /// <summary>An input the blueprint answers with a secret in a vault, closed to everyone else.</summary>
    public static InputDeclaration Secret(string name, string vaultPath, string key, string? version = null) =>
        new(name, Bindings: [InputBinding.FromSecret(string.Empty, new SecretReference(vaultPath, key, version))]);

    /// <summary>An input a side supplies and the blueprint answers nothing for.</summary>
    public static InputDeclaration SuppliedBy(
        InputProvider provider,
        string name,
        string? typeSchema = null,
        bool required = false) =>
        new(name, typeSchema, required, Bindings: [InputBinding.Supplied(string.Empty, provider)]);

    /// <summary>
    /// An input answered member by member — <c>("repository", "artifact.repository")</c> — each member provided by
    /// <paramref name="provider"/>.
    /// </summary>
    public static InputDeclaration Members(
        string name,
        InputProvider? provider,
        params (string Path, string Reference)[] members) =>
        new(name, Bindings: [.. members.Select(member => InputBinding.Read(member.Path, member.Reference).WithProvider(provider))]);

    /// <summary>
    /// The rows a draft holds once these are declared — through the aggregate, the only way rows come to exist.
    /// </summary>
    public static IReadOnlyCollection<InputDefinition> Inputs(params InputDeclaration[] inputs) =>
        [.. Draft(BlueprintType.Component, inputs, []).InputsAt(null)];

    /// <summary>
    /// Rows written on a blueprint of <paramref name="type"/>, whose vocabulary they are checked against — an environment
    /// blueprint's at its foundation.
    /// </summary>
    public static IReadOnlyCollection<InputDefinition> InputsOf(BlueprintType type, params InputDeclaration[] inputs) =>
        Draft(type, inputs, []) is var version ? [.. version.InputsAt(version.OwnLevel)] : [];

    /// <summary>A draft version of a blueprint of <paramref name="type"/> declaring these inputs.</summary>
    public static BlueprintVersion VersionOf(BlueprintType type, params InputDeclaration[] inputs) => Draft(type, inputs, []);

    public static IReadOnlyCollection<OutputDefinition> Outputs(params OutputDeclaration[] outputs) =>
        [.. Draft(BlueprintType.Component, [], outputs).OutputsAt(null)];

    private static BlueprintVersion Draft(
        BlueprintType type,
        IEnumerable<InputDeclaration> inputs,
        IEnumerable<OutputDeclaration> outputs)
    {
        var blueprint = Blueprint.For(
            type, QualifiedName.Parse("tests/contract"), BlueprintToolType.Helm,
            Guid.CreateVersion7(), description: null, createdById: null);
        var source = new GitSource("https://example.test/charts", "main");

        return blueprint is EnvironmentBlueprint environment
            ? environment.DraftNewVersion(
                "1.0.0", source, tool: null, description: null, createdByUserId: null,
                inputs: inputs, outputs: outputs)
            : WorkloadBlueprint.Of(blueprint).DraftNewVersion(
                "1.0.0", source, tool: null, description: null, createdByUserId: null, inputs: inputs, outputs: outputs);
    }
}
