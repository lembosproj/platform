using System.Text.Json;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>
/// A Google service account's key, as the JSON file Google gives once when the key is made: the account it is for, the
/// private key, and the universe it was issued in.
/// </summary>
/// <remarks>
/// Read where the key is given and wherever it is used, so a file that is not a service account's key is refused with
/// what it is, rather than failing later at Google with an error about a signature.
/// </remarks>
/// <param name="ServiceAccount">The account's email, the file's <c>client_email</c>.</param>
/// <param name="PrivateKeyId">The key's id, which Google finds its public half by.</param>
/// <param name="UniverseDomain">The universe the key was issued in; Google's own where the file names none.</param>
public sealed record GcpServiceAccountKey(string ServiceAccount, string PrivateKey, string? PrivateKeyId, string UniverseDomain)
{
    /// <summary>The key a file holds, or a refusal saying what the file is instead.</summary>
    public static GcpServiceAccountKey Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new OrchestratorDomainException("A service account key credential needs the key: the JSON file Google gives when the key is made.");

        JsonElement root;

        try
        {
            using var document = JsonDocument.Parse(json);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new OrchestratorDomainException(
                "A service account key is the JSON file Google gives when the key is made; this is not JSON.");
        }

        if (root.ValueKind != JsonValueKind.Object)
            throw new OrchestratorDomainException("A service account key is a JSON object, as Google gives it.");

        var type = Text(root, "type");

        if (type != "service_account")
        {
            throw new OrchestratorDomainException(type is null
                ? "This file says no type. A service account key says \"type\": \"service_account\"."
                : $"This is a '{type}' file, not a service account key. Make a key for the service account and give its JSON file.");
        }

        return new GcpServiceAccountKey(
            Text(root, "client_email")
                ?? throw new OrchestratorDomainException("This key file names no client_email: the service account it is for."),
            Text(root, "private_key")
                ?? throw new OrchestratorDomainException("This key file holds no private_key."),
            Text(root, "private_key_id"),
            Text(root, "universe_domain") ?? GcpUniverse.Default);
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;
}

/// <summary>Google's universes: its own, and the sovereign clouds that run their own under another domain.</summary>
public static class GcpUniverse
{
    /// <summary>Google's own universe, which every project and key is in unless a sovereign cloud runs it.</summary>
    public const string Default = "googleapis.com";

    /// <summary>A universe's domain, checked and lower-cased; Google's own where none is given.</summary>
    public static string Of(string? domain)
    {
        var given = string.IsNullOrWhiteSpace(domain) ? Default : domain.Trim();

        return Uri.CheckHostName(given) == UriHostNameType.Dns && given.Contains('.', StringComparison.Ordinal)
            ? given.ToLowerInvariant()
            : throw new OrchestratorDomainException(
                $"'{given}' is not a universe domain. Google's own is {Default}; a sovereign cloud names its own.");
    }
}
