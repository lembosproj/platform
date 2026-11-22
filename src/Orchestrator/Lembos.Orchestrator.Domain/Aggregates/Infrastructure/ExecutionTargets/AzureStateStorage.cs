using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// Where levels keep their state in an Azure subscription: a storage account's container, in a resource group and a
/// location of the subscription. It is the Azure twin of an AWS account's <see cref="StateBucket"/>.
/// </summary>
/// <remarks>Only the location is required. The platform names and makes the rest on first use (ADR011).</remarks>
public sealed class AzureStateStorage : StateStore
{
    /// <summary>
    /// Where the storage account is. It is unrelated to the region the work provisions into, which comes from the slot.
    /// </summary>
    public string Location { get; private set; } = null!;

    public string? ResourceGroup { get; private set; }

    /// <summary>3 to 24 lower-case letters and digits, unique across Azure.</summary>
    public string? StorageAccount { get; private set; }

    /// <summary>3 to 63 lower-case letters, digits and single hyphens.</summary>
    public string? Container { get; private set; }

    // EF Core
    private AzureStateStorage() { }

    public AzureStateStorage(string location, string? resourceGroup = null, string? storageAccount = null, string? container = null)
    {
        Location = string.IsNullOrWhiteSpace(location)
            ? throw new OrchestratorDomainException("Azure state storage needs the location its storage account is in — westeurope, say.")
            : location.Trim().ToLowerInvariant();
        ResourceGroup = string.IsNullOrWhiteSpace(resourceGroup) ? null : resourceGroup.Trim();
        StorageAccount = string.IsNullOrWhiteSpace(storageAccount)
            ? null
            : Named(storageAccount, 3, 24, hyphens: false,
                "A storage account's name is 3 to 24 lower-case letters and digits, unique across Azure.");
        Container = string.IsNullOrWhiteSpace(container)
            ? null
            : Named(container, 3, 63, hyphens: true,
                "A container's name is 3 to 63 lower-case letters, digits and single hyphens, starting and ending with a letter or digit.");
    }

    public override ExecutionTargetType KeptBy => ExecutionTargetType.AzureSubscription;

    private protected override string What =>
        "State storage is an Azure storage account, which only an Azure subscription keeps.";

    public override string ToString() =>
        StorageAccount is null
            ? $"storage made in {Location}"
            : StorageAccount + (Container is null ? string.Empty : $"/{Container}");

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Location;
        yield return ResourceGroup;
        yield return StorageAccount;
        yield return Container;
    }

    private static string Named(string value, int shortest, int longest, bool hyphens, string rule)
    {
        var name = value.Trim();

        return name.Length >= shortest && name.Length <= longest
               && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || (hyphens && c == '-'))
               && char.IsAsciiLetterOrDigit(name[0]) && char.IsAsciiLetterOrDigit(name[^1])
               && !name.Contains("--", StringComparison.Ordinal)
            ? name
            : throw new OrchestratorDomainException($"'{name}' is not a valid name. {rule}");
    }
}
