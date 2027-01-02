using System.Security.Cryptography;

namespace Lembos.Setup;

/// <summary>What one run did to one Secret, for the job log. Never carries a value.</summary>
internal sealed record SecretOutcome(string Name, string Action, IReadOnlyList<string> Written);

/// <summary>
/// Brings each Secret in a <see cref="SetupSpec"/> into existence without disturbing what is already there.
/// </summary>
/// <remarks>
/// One rule per value, applied in this order:
/// <list type="number">
/// <item>a value given in the spec is written — somebody stated it in their values, so it is what they mean;</item>
/// <item>a public half or a copy is worked out from its source again on every run, so it cannot drift from it;</item>
/// <item>a value already in the cluster is kept — it may be the key every token was signed with;</item>
/// <item>anything still missing is generated.</item>
/// </list>
/// Nothing is ever removed, and this tool alone rotates nothing. To rotate a value, delete the key or the Secret
/// and run the tool again. That is a decision somebody makes, not a side effect of a sync. The one exception is a
/// certificate this tool issued that does not cover a name the release now needs: it is issued again, from a new CA.
/// </remarks>
internal sealed class SecretReconciler(ISecretStore store)
{
    private const string TlsType = "kubernetes.io/tls";

    private IReadOnlyDictionary<string, string> _labels = new Dictionary<string, string>();

    public async Task<IReadOnlyList<SecretOutcome>> ApplyAsync(SetupSpec spec, CancellationToken cancellationToken)
    {
        _labels = spec.Labels ?? new Dictionary<string, string>();
        List<SecretOutcome> outcomes = [];

        foreach (var secret in spec.Secrets)
        {
            var existing = await store.GetAsync(secret.Name, cancellationToken);

            if (existing is not null && existing.Type != secret.Type)
            {
                // The type of a Secret cannot be changed in place, and guessing which one is wrong would mean
                // deleting somebody's Secret.
                throw new InvalidOperationException(
                    $"Secret {secret.Name} exists with type {existing.Type}, and this release needs {secret.Type}. "
                    + "Point the release at another name, or delete it if nothing depends on it.");
            }

            var current = existing?.Data ?? new Dictionary<string, string>();
            var desired = await DesiredAsync(secret, current, cancellationToken);

            var changed = desired
                .Where(entry => !current.TryGetValue(entry.Key, out var value) || value != entry.Value)
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

            if (existing is null)
            {
                await store.CreateAsync(secret.Name, secret.Type, desired, _labels, cancellationToken);
                outcomes.Add(new SecretOutcome(secret.Name, "created", [.. desired.Keys.Order()]));
            }
            else if (changed.Count > 0)
            {
                await store.MergeAsync(secret.Name, changed, cancellationToken);
                outcomes.Add(new SecretOutcome(secret.Name, "updated", [.. changed.Keys.Order()]));
            }
            else
            {
                outcomes.Add(new SecretOutcome(secret.Name, "unchanged", []));
            }
        }

        return outcomes;
    }

    private async Task<Dictionary<string, string>> DesiredAsync(
        SecretSpec secret,
        IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken)
    {
        var described = new[] { secret.Entries is not null, secret.KeyPair is not null, secret.LocalCa is not null }
            .Count(present => present);

        if (described != 1)
        {
            throw new InvalidOperationException(
                $"Secret {secret.Name} must be described by exactly one of entries, keyPair and localCa.");
        }

        if (secret.KeyPair is { } keyPair)
            return KeyPair(secret, keyPair, current);

        if (secret.LocalCa is { } localCa)
            return await LocalCaAsync(secret, localCa, current, cancellationToken);

        Dictionary<string, string> desired = new(StringComparer.Ordinal);

        foreach (var entry in secret.Entries!)
            desired[entry.Key] = await EntryAsync(secret.Name, entry, current, desired, cancellationToken);

        return desired;
    }

    private async Task<string> EntryAsync(
        string secretName,
        EntrySpec entry,
        IReadOnlyDictionary<string, string> current,
        IReadOnlyDictionary<string, string> desired,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(entry.Value))
            return entry.Value;

        // The public half is derived from its private key on every run, never kept: a public key that
        // drifted from the private one would be a client nothing can authenticate as. The source is an entry
        // of this Secret decided earlier in this run, or one of another Secret already in the cluster.
        if (entry.PublicKeyOf is { } keySource)
        {
            string? privateKey = null;

            if (keySource.Secret == secretName)
            {
                desired.TryGetValue(keySource.Key, out privateKey);
            }
            else if (await store.GetAsync(keySource.Secret, cancellationToken) is { } holder)
            {
                holder.Data.TryGetValue(keySource.Key, out privateKey);
            }

            if (string.IsNullOrEmpty(privateKey))
            {
                throw new InvalidOperationException(
                    $"{secretName}/{entry.Key} is the public half of {keySource.Secret}/{keySource.Key}, which does not "
                    + "exist yet. List the private key before its public half.");
            }

            return SecretMaterial.PublicKeyOf(privateKey);
        }

        // A copy follows its source on every run rather than being kept: it exists because two consumers
        // want the same credential in two shapes, and a copy that drifted from its source would be a second
        // credential nobody chose.
        if (entry.CopyFrom is { } source)
        {
            var from = await store.GetAsync(source.Secret, cancellationToken);

            if (from is null || !from.Data.TryGetValue(source.Key, out var copied))
            {
                throw new InvalidOperationException(
                    $"{secretName}/{entry.Key} copies {source.Secret}/{source.Key}, which does not exist. List the "
                    + "source before the copy, or create it first.");
            }

            return copied;
        }

        if (current.TryGetValue(entry.Key, out var kept) && kept.Length > 0)
            return kept;

        return entry.Generate switch
        {
            Generator.Key256 => SecretMaterial.Key256(),
            Generator.Token => SecretMaterial.Token(),
            Generator.Password => SecretMaterial.Password(),
            Generator.RsaPrivateKey => SecretMaterial.RsaPrivateKeyPem(),
            null => throw new InvalidOperationException(
                $"{secretName}/{entry.Key} has no value, no source and no generator, and is not in the cluster. "
                + "It cannot be generated, so it has to be given."),
            _ => throw new InvalidOperationException($"Unknown generator {entry.Generate} for {secretName}/{entry.Key}.")
        };
    }

    private static Dictionary<string, string> KeyPair(
        SecretSpec secret,
        KeyPairSpec keyPair,
        IReadOnlyDictionary<string, string> current)
    {
        if (!string.IsNullOrEmpty(keyPair.Certificate) || !string.IsNullOrEmpty(keyPair.PrivateKey))
        {
            if (string.IsNullOrEmpty(keyPair.Certificate) || string.IsNullOrEmpty(keyPair.PrivateKey))
            {
                throw new InvalidOperationException(
                    $"{secret.Name} was given half a key pair. Give both the certificate and the private key.");
            }

            return Tls(keyPair.Certificate, keyPair.PrivateKey);
        }

        // Both halves or neither: a certificate kept beside a regenerated key is a pair that does not match.
        if (current.TryGetValue("tls.crt", out var certificate) && current.TryGetValue("tls.key", out var key))
            return Tls(certificate, key);

        var generated = SecretMaterial.SelfSigned(keyPair.Subject, keyPair.ValidityDays);

        return Tls(generated.Certificate, generated.PrivateKey);
    }

    private async Task<Dictionary<string, string>> LocalCaAsync(
        SecretSpec secret,
        LocalCaSpec localCa,
        IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken)
    {
        if (secret.Type != TlsType)
            throw new InvalidOperationException($"{secret.Name} holds a server certificate, so its type is {TlsType}.");

        var ca = await store.GetAsync(localCa.CaSecret, cancellationToken);
        var client = localCa.Client is { } clientSpec ? await store.GetAsync(clientSpec.Secret, cancellationToken) : null;

        if (client is not null && client.Type != TlsType)
        {
            throw new InvalidOperationException(
                $"Secret {localCa.Client!.Secret} exists with type {client.Type}, and this release needs {TlsType}. "
                + "Point the release at another name, or delete it if nothing depends on it.");
        }

        string? replaced = null;

        // Kept only as a set. A server certificate whose CA is gone cannot be verified by anything, and the CA
        // key is not kept, so the only consistent repair is a new pair of both — and of the client certificate
        // beside them, which the server verifies against that same CA.
        if (ca is not null
            && ca.Data.TryGetValue("ca.crt", out var caCertificate)
            && current.TryGetValue("tls.crt", out var certificate)
            && current.TryGetValue("tls.key", out var key)
            && (localCa.Client is null || (client is not null
                                           && client.Data.ContainsKey("tls.crt")
                                           && client.Data.ContainsKey("tls.key"))))
        {
            // A release that adds a service adds its names, and every caller refuses a certificate without them. One
            // issued with a client certificate is kept all the same: the server it is for, Temporal, reads its CA only
            // as it starts, and would refuse the new client.
            if (localCa.Client is not null || SecretMaterial.Names(certificate, localCa.Hosts))
                return Issued(certificate, key, caCertificate, localCa.Bundle);

            replaced = SecretMaterial.FirstCertificate(caCertificate);
        }

        // A name of its own, because OpenSSL looks for an issuer by name and would try the wrong one of two.
        var caSubject = replaced is null
            ? localCa.CaSubject
            : $"{localCa.CaSubject} {RandomNumberGenerator.GetHexString(8, lowercase: true)}";

        var (issuer, server, issuedClient) = SecretMaterial.IssuedByLocalCa(
            caSubject, localCa.Hosts, localCa.ValidityDays, localCa.Client?.Subject);

        // Services restart one at a time, so for a while some still present a certificate from the CA before this one.
        if (replaced is not null)
            issuer = issuer.TrimEnd() + "\n" + replaced.TrimEnd() + "\n";

        var caData = new Dictionary<string, string>(StringComparer.Ordinal) { ["ca.crt"] = issuer };

        if (ca is null)
            await store.CreateAsync(localCa.CaSecret, "Opaque", caData, _labels, cancellationToken);
        else
            await store.MergeAsync(localCa.CaSecret, caData, cancellationToken);

        if (localCa.Client is { } written && issuedClient is not null)
        {
            var clientData = Issued(issuedClient.Certificate, issuedClient.PrivateKey, issuer, bundle: false);

            if (client is null)
                await store.CreateAsync(written.Secret, TlsType, clientData, _labels, cancellationToken);
            else
                await store.MergeAsync(written.Secret, clientData, cancellationToken);
        }

        return Issued(server.Certificate, server.PrivateKey, issuer, localCa.Bundle);
    }

    private static Dictionary<string, string> Issued(string certificate, string key, string ca, bool bundle)
    {
        var data = new Dictionary<string, string>(Tls(certificate, key), StringComparer.Ordinal) { ["ca.crt"] = ca };

        // Derived from the pair on every run rather than kept, so it can never be a third thing that disagrees.
        if (bundle)
            data["tls.pem"] = certificate.TrimEnd() + "\n" + key.TrimEnd() + "\n";

        return data;
    }

    private static Dictionary<string, string> Tls(string certificate, string key) =>
        new(StringComparer.Ordinal) { ["tls.crt"] = certificate, ["tls.key"] = key };
}
