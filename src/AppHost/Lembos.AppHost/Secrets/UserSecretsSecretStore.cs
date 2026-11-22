using Lembos.Setup;
using Microsoft.Extensions.Configuration;

namespace Lembos.AppHost.Secrets;

/// <summary>The setup job's Secrets, kept as the app host's parameters.</summary>
/// <remarks>
/// Reads through configuration rather than the secrets file, so a value given in any way a parameter can be given
/// (<c>aspire secret set</c>, an environment variable, the command line) counts as existing. It is kept, not hidden
/// behind a generated value that nobody reads.
/// <para>
/// Writes go through Aspire's user-secrets manager, the writer behind <c>aspire secret set</c>, so every other key in
/// the file survives and two writers never race over its format. They also go into configuration, so a parameter
/// declared a line later resolves without waiting for the file watcher to reload it.
/// </para>
/// </remarks>
internal sealed class UserSecretsSecretStore(
    IConfiguration configuration,
    IUserSecretsManager userSecrets,
    IReadOnlyList<LocalSecret> layout) : ISecretStore
{
    public Task<StoredSecret?> GetAsync(string name, CancellationToken cancellationToken)
    {
        var keys = layout.Where(secret => secret.Secret == name).ToList();

        var data = keys
            .Select(secret => (secret.Key, Value: configuration[ConfigurationKey(secret.Parameter)]))
            .Where(entry => !string.IsNullOrEmpty(entry.Value))
            .ToDictionary(entry => entry.Key, entry => entry.Value!, StringComparer.Ordinal);

        return Task.FromResult(data.Count == 0 ? null : new StoredSecret(keys[0].Type, data));
    }

    public Task CreateAsync(
        string name,
        string type,
        IReadOnlyDictionary<string, string> data,
        IReadOnlyDictionary<string, string> labels,
        CancellationToken cancellationToken) => WriteAsync(name, data);

    public Task MergeAsync(string name, IReadOnlyDictionary<string, string> data, CancellationToken cancellationToken) =>
        WriteAsync(name, data);

    internal static string ConfigurationKey(string parameter) => $"Parameters:{parameter}";

    private Task WriteAsync(string name, IReadOnlyDictionary<string, string> data)
    {
        foreach (var (key, value) in data)
        {
            var parameter = layout.SingleOrDefault(secret => secret.Secret == name && secret.Key == key)
                            ?? throw new InvalidOperationException(
                                $"{name}/{key} has no parameter in the app host's layout. Add it to LocalSetupSpec.");

            var configurationKey = ConfigurationKey(parameter.Parameter);

            // False only for a host with no UserSecretsId; the value then lasts this run, as Aspire's own
            // generated parameters do there.
            _ = userSecrets.TrySetSecret(configurationKey, value);
            configuration[configurationKey] = value;
        }

        return Task.CompletedTask;
    }
}
