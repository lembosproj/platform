namespace Lembos.AppHost.Platform;

/// <summary>One setting that the platform contract sends to one component.</summary>
/// <param name="Component">The app-host resource name it is sent to.</param>
/// <param name="Key">
/// In configuration-path form, such as <c>Directory:Deprovisioning:MaxRatio</c>, not the double-underscore form
/// the environment uses.
/// </param>
/// <param name="Value">The literal value, or null when this setting carries a secret.</param>
/// <param name="SecretParameter">
/// The name of the parameter that supplies the value, or null for a literal. A name rather than the value, so this
/// record can be built and inspected without an app host, and never holds a credential.
/// </param>
/// <remarks>
/// Literals and secrets are kept apart because a deployment treats them differently: a literal becomes an entry in a
/// Helm values file, and a secret becomes a <c>secretKeyRef</c>.
/// </remarks>
internal sealed record PlatformSetting(string Component, string Key, string? Value, string? SecretParameter)
{
    internal static PlatformSetting Literal(string component, string key, string value) =>
        new(component, key, value, SecretParameter: null);

    internal static PlatformSetting Secret(string component, string key, string parameterName) =>
        new(component, key, Value: null, SecretParameter: parameterName);

    /// <summary>The section this setting lands in — everything before the last segment.</summary>
    internal string Section => Key.LastIndexOf(':') is var index and > 0 ? Key[..index] : string.Empty;

    public override string ToString() =>
        $"{Component,-14} {Key} = {(SecretParameter is { } secret ? $"<{secret}>" : Value)}";
}
