using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    private sealed record InputValueRecord(
        string Name,
        string? LiteralJson,
        string? Reference,
        string? Template,
        string? Derived,
        SecretRecord? Secret = null)
    {
        public static InputValueRecord Of(InputValue value) => value.Expression switch
        {
            LiteralExpression literal => new(value.Name, literal.Json, null, null, null),
            ReferenceExpression reference => new(value.Name, null, reference.Reference.ToString(), null, null),
            TemplateExpression template => new(value.Name, null, null, template.Text, null),
            DerivationExpression derivation => new(value.Name, null, null, null, derivation.Name),
            SecretExpression { Secret: var secret } => new(
                value.Name, null, null, null, null, new SecretRecord(secret.VaultPath, secret.Key, secret.VaultVersion)),
            var other => throw new InvalidOperationException($"'{value.Name}': no stored shape for {other.GetType().Name}.")
        };
    }

    /// <summary>A pointer into a vault, stored as written: it is not a secret (ADR014).</summary>
    private sealed record SecretRecord(string VaultPath, string Key, string? Version);

    /// <summary>
    /// The values an environment version supplies for its substrate blueprint. A column, unlike a spec version's table:
    /// that table exists so "which spec versions read this catalogue entry" is an indexed lookup, and nobody asks that
    /// of an environment's substrate values.
    /// </summary>
    internal sealed class InputValueListConverter() : ValueConverter<List<InputValue>, string>(
        values => JsonSerializer.Serialize(values.Select(InputValueRecord.Of), Json),
        json => (JsonSerializer.Deserialize<List<InputValueRecord>>(json, Json) ?? new List<InputValueRecord>())
            .Select(record => Rehydrate(record))
            .ToList());

    /// <summary>
    /// Turns one stored value back into an input value through the factory that matches its shape. A row the domain
    /// would never have accepted fails on read.
    /// </summary>
    private static InputValue Rehydrate(InputValueRecord record) => record switch
    {
        { LiteralJson: { } literal } => InputValue.Literal(record.Name, literal),
        { Reference: { } written } when ValueReference.TryReadWritten(written, out var reference) =>
            InputValue.From(record.Name, reference),
        { Template: { } template } => InputValue.FromTemplate(record.Name, template),
        { Derived: { } derived } => InputValue.FromDerivation(record.Name, derived),
        { Secret: { } secret } => InputValue.FromSecret(
            record.Name, new SecretReference(secret.VaultPath, secret.Key, secret.Version)),
        _ => throw new InvalidOperationException(
            $"'{record.Name}': a stored input value carries no resolvable shape.")
    };

    /// <summary>A stored input value, or null when its shape no longer resolves.</summary>
    private static InputValue? TryRehydrate(InputValueRecord record)
    {
        try
        {
            return Rehydrate(record);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    internal sealed class InputValueListComparer() : ValueComparer<List<InputValue>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        values => values.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        values => values.ToList());
}
