using System.Net;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>
/// Whether a run's sign-in reads the state container a subscription names, as its <c>azurerm</c> backend would: the
/// storage account from Resource Manager, then the container from the blob service. It makes nothing (ADR018).
/// </summary>
internal static class AzureStateStorageProbe
{
    /// <param name="subscription">What reading the subscription found, which this adds to.</param>
    public static async Task<ProbeResult> CheckAsync(AzureStateStorageApi api, ProbeResult subscription, CancellationToken ct)
    {
        var store = api.Store;

        try
        {
            var account = await api.ReadAccountAsync(ct);

            if (account.Status == HttpStatusCode.NotFound)
                return Adding($"Its state storage {store.StorageAccount} is made on first use, in {store.Location}.");

            if (!account.Succeeded)
            {
                return new ProbeResult(
                    VerificationStatus.Misconfigured,
                    $"{subscription.Message} Reading its state storage account {store.StorageAccount}, Azure answered "
                    + $"{(int)account.Status}{account.Said}.");
            }

            var container = await api.ListStateBlobsAsync(ct);

            if (container.Succeeded)
                return Adding($"It reads its state container {store}.");

            if (container.Status == HttpStatusCode.NotFound)
                return Adding($"Its state container {store} is made on first use.");

            if (container.Status == HttpStatusCode.Forbidden)
            {
                var made = account.Property("tags", AzureStateStore.PurposeTag) == AzureStateStore.StatePurpose;

                return new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"{subscription.Message} It may not read its state container {store}{container.Said}: give it Storage "
                    + $"Blob Data Contributor on storage account {store.StorageAccount}."
                    + (made ? " The platform made that storage, so a run gives the role itself if it may give roles." : string.Empty));
            }

            return new ProbeResult(
                VerificationStatus.Misconfigured,
                $"{subscription.Message} Reading its state container {store}, the blob service answered "
                + $"{(int)container.Status}{container.Said}.");
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(
                VerificationStatus.Unreachable,
                $"{subscription.Message} Its state container {store} did not answer at {api.ContainerUrl}: {Probes.Innermost(error)}");
        }

        ProbeResult Adding(string line) => subscription with { Message = $"{subscription.Message} {line}" };
    }
}
