using System.Text.RegularExpressions;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Attributes that a module's drift check does not count, in every resource of one type or in one resource. Something
/// other than the module is meant to change them, such as an autoscaling group's desired capacity, or the tags that a
/// provider's default tags fill. A chart's rules are <see cref="ObjectDriftIgnore"/>.
/// </summary>
/// <remarks>
/// The blueprint version says this, because a blueprint applies a module it does not own and cannot add an
/// <c>ignore_changes</c> to it. A step of an address written without its key covers each key of it, as <c>-target</c>
/// does: <c>aws_autoscaling_group.web</c> covers <c>aws_autoscaling_group.web[0]</c> (see ADR005).
/// </remarks>
public sealed partial record ResourceDriftIgnore
{
    /// <summary>The most rules a module may have, so a reader can still check the list.</summary>
    public const int MaxRules = 50;

    public const int MaxAttributes = 20;

    /// <param name="type">The resource type, as the module writes it: <c>aws_autoscaling_group</c>.</param>
    /// <param name="address">
    /// One resource of that type, by its address as the drift report names it: <c>aws_autoscaling_group.web</c>,
    /// <c>module.app.aws_autoscaling_group.web[0]</c>. Null for every resource of the type, in any module.
    /// </param>
    /// <param name="attributes">
    /// Each attribute as <c>ignore_changes</c> names it: <c>desired_capacity</c>, <c>tags_all["team"]</c>,
    /// <c>ebs_block_device[0].volume_size</c>.
    /// </param>
    public ResourceDriftIgnore(string type, string? address, IReadOnlyList<string> attributes)
    {
        Type = type?.Trim() is { Length: > 0 and <= 128 } trimmedType && TypePattern().IsMatch(trimmedType)
            ? trimmedType
            : throw new OrchestratorDomainException(
                $"'{type}' is not a resource type. Write it as the module does: aws_autoscaling_group.");

        if (!string.IsNullOrWhiteSpace(address))
        {
            var trimmedAddress = address.Trim();

            if (trimmedAddress.Length > 512 || AddressPattern().Match(trimmedAddress) is not { Success: true } parsed)
            {
                throw new OrchestratorDomainException(
                    $"'{address}' is not a resource's address. Write it as the drift report names it: "
                    + "aws_autoscaling_group.web, or module.app.aws_autoscaling_group.web[0].");
            }

            if (parsed.Groups["type"].Value != Type)
            {
                throw new OrchestratorDomainException(
                    $"'{trimmedAddress}' is of type {parsed.Groups["type"].Value}, and this rule is for {Type}.");
            }

            Address = trimmedAddress;
        }

        if (attributes is null || attributes.Count == 0)
            throw new OrchestratorDomainException($"A rule for {Said} names no attribute to leave out.");

        if (attributes.Count > MaxAttributes)
        {
            throw new OrchestratorDomainException(
                $"A rule for {Said} names {attributes.Count} attributes; at most {MaxAttributes}.");
        }

        List<string> checkedAttributes = [];

        foreach (var attribute in attributes)
        {
            var trimmed = attribute?.Trim() ?? string.Empty;

            if (trimmed.Length is 0 or > 256 || !AttributePattern().IsMatch(trimmed))
            {
                throw new OrchestratorDomainException(
                    $"'{attribute}' is not an attribute. Write it as ignore_changes does: desired_capacity, "
                    + "tags_all[\"team\"].");
            }

            if (!checkedAttributes.Contains(trimmed, StringComparer.Ordinal))
                checkedAttributes.Add(trimmed);
        }

        Attributes = checkedAttributes;
    }

    public string Type { get; }

    public string? Address { get; }

    public IReadOnlyList<string> Attributes { get; }

    /// <summary>
    /// A module's whole list, as a version keeps it: at most <see cref="MaxRules"/>, and one rule for each type and
    /// address.
    /// </summary>
    public static IReadOnlyList<ResourceDriftIgnore> Checked(IReadOnlyList<ResourceDriftIgnore> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        if (rules.Count > MaxRules)
            throw new OrchestratorDomainException($"A module leaves out {rules.Count} rules' worth of attributes; at most {MaxRules}.");

        if (rules.GroupBy(rule => (rule.Type, rule.Address)).FirstOrDefault(same => same.Count() > 1) is { } twice)
            throw new OrchestratorDomainException($"Two rules are for {twice.First().Said}: put their attributes in one.");

        return [.. rules];
    }

    /// <summary>What it is about, as a message names it: <c>every aws_autoscaling_group</c>, or the address.</summary>
    public string Said => Address ?? $"every {Type}";

    public bool Equals(ResourceDriftIgnore? other) =>
        other is not null && Type == other.Type && Address == other.Address && Attributes.SequenceEqual(other.Attributes);

    public override int GetHashCode() => HashCode.Combine(Type, Address, Attributes.Count);

    /// <summary>As the content hash keeps it: <c>aws_autoscaling_group.web desired_capacity</c>.</summary>
    public override string ToString() => $"{Address ?? Type} {string.Join(' ', Attributes)}";

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$")]
    private static partial Regex TypePattern();

    /// <summary>
    /// Module steps, then the resource's type and name. A step's key is a number or a quoted string. A data source does
    /// not match, because a drift check reads only what the module manages.
    /// </summary>
    [GeneratedRegex("""^(?:module\.[A-Za-z_][A-Za-z0-9_-]*(?:\[(?:[0-9]+|"(?:[^"\\]|\\.)*")\])?\.)*(?<type>[A-Za-z_][A-Za-z0-9_-]*)\.[A-Za-z_][A-Za-z0-9_-]*(?:\[(?:[0-9]+|"(?:[^"\\]|\\.)*")\])?$""")]
    private static partial Regex AddressPattern();

    /// <summary>An attribute's name, then any <c>.name</c>, <c>["key"]</c> or <c>[0]</c> steps into it.</summary>
    [GeneratedRegex("""^[A-Za-z_][A-Za-z0-9_-]*(?:\.[A-Za-z_][A-Za-z0-9_-]*|\[(?:[0-9]+|"(?:[^"\\]|\\.)*")\])*$""")]
    private static partial Regex AttributePattern();
}
