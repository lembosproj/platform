using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates;

/// <summary>
/// Points to a secret stored in an external vault: a path, a key, and optionally the vault's version of it. It never
/// holds the value. A pointer is not a secret, so it is stored and shown as written (see ADR014).
/// </summary>
public class SecretReference : ValueObject
{
    public string VaultPath { get; private set; } = null!;
    public string Key { get; private set; } = null!;
    public string? VaultVersion { get; private set; }

    // EF Core
    private SecretReference() { }

    public SecretReference(string vaultPath, string key, string? vaultVersion)
    {
        if (string.IsNullOrWhiteSpace(vaultPath))
            throw new OrchestratorDomainException("Vault path is required.");
        if (string.IsNullOrWhiteSpace(key))
            throw new OrchestratorDomainException("Secret key is required.");

        VaultPath = vaultPath;
        Key = key;
        VaultVersion = vaultVersion;
    }

    /// <summary>
    /// The same pointer as a new instance, for a second owner. An owned value is stored as part of one row.
    /// </summary>
    internal SecretReference Copy() => new(VaultPath, Key, VaultVersion);

    /// <summary>As an author reads it: <c>path#key</c>, with <c>@version</c> where one is pinned.</summary>
    public override string ToString() => $"{VaultPath}#{Key}{(VaultVersion is { } version ? $"@{version}" : string.Empty)}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return VaultPath;
        yield return Key;
        yield return VaultVersion;
    }
}
