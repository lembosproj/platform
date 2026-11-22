using Lembos.Setup;

// The chart's setup job. It reads what the release needs from the spec the chart rendered, and makes each
// Secret exist: a value given in values.yaml is written, a value already in the cluster is kept, anything
// missing is generated. See SecretReconciler for why nothing is ever removed or rotated here.
//
//   Lembos.Setup [spec-path]          default: /etc/lembos-setup/spec.json
//
// Exit codes: 0 when every Secret is in place, 1 when any is not — the Job then fails, and with it the
// install, before a service starts against a key that was never made.
const string defaultSpecPath = "/etc/lembos-setup/spec.json";

var specPath = args.Length > 0 ? args[0] : defaultSpecPath;

using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));

try
{
    var spec = SetupSpec.Parse(await File.ReadAllTextAsync(specPath, cancellation.Token));

    using var store = KubernetesSecretStore.InCluster();
    var outcomes = await new SecretReconciler(store).ApplyAsync(spec, cancellation.Token);

    // Names and keys only. A value in a job log outlives the Secret it came from.
    foreach (var outcome in outcomes)
    {
        var keys = outcome.Written.Count > 0 ? $" ({string.Join(", ", outcome.Written)})" : string.Empty;
        Console.WriteLine($"{outcome.Name}: {outcome.Action}{keys}");
    }

    return 0;
}
catch (Exception exception) when (exception is InvalidOperationException or IOException or HttpRequestException
                                      or System.Text.Json.JsonException or OperationCanceledException)
{
    await Console.Error.WriteLineAsync($"Setup failed: {exception.Message}");
    return 1;
}
