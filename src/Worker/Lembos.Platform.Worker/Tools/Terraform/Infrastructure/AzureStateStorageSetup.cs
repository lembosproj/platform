using System.Net;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// Makes the Azure storage that holds a level's state, when it does not exist yet, and makes sure the run may read it.
/// It does for state in Azure what <see cref="StateBackendBootstrap"/> does for state in S3.
/// </summary>
/// <remarks>
/// <b>Signed in as the run.</b> The run's own service principal or managed identity makes everything this class makes.
/// So the roles the run already has decide what it may do here, and nothing is made with more rights than those.
/// <para>
/// <b>A role only on storage the platform made.</b> A run reads its state with Storage Blob Data Contributor. No role
/// on the storage account includes that role. On storage that the platform made, which carries a tag that says so, the
/// run's identity is given that role there, if it may give roles. On an operator's own storage, the operator decides
/// who gets roles. So a run without the role is refused before <c>init</c>, and the message names the role to give.
/// </para>
/// </remarks>
internal sealed class AzureStateStorageSetup(IHttpClientFactory clients, ILogger<AzureStateStorageSetup> logger)
{
    public const string HttpClientName = "azure-state-storage";

    /// <summary>How long to wait before asking Azure again, while it makes an account or applies a role.</summary>
    internal TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How many times to ask Azure again. At the interval above, that is five minutes.</summary>
    internal int PollAttempts { get; init; } = 30;

    public Task EnsureAsync(AzureRmStateBackend backend, IssuedSession session, CancellationToken ct)
    {
        var (credential, who) = AzureSignIn.For(session);

        if (!AzureClouds.TryParse(backend.Cloud, out var cloud))
            throw new InvalidOperationException($"State in Azure names the cloud '{backend.Cloud}', which is not one of {AzureClouds.Accepted}.");

        var api = AzureStateStorageApi.For(clients.CreateClient(HttpClientName), credential, backend.Store, cloud, emulatorUrl: null);

        return EnsureAsync(api, who, ct);
    }

    internal async Task EnsureAsync(AzureStateStorageApi api, string who, CancellationToken ct)
    {
        var store = api.Store;
        var account = await api.ReadAccountAsync(ct);

        if (account.Status == HttpStatusCode.NotFound)
            account = await MakeAccountAsync(api, who, ct);
        else
            Require(account, who, $"read storage account {store.StorageAccount}");

        var container = await api.ReadContainerAsync(ct);

        if (container.Status == HttpStatusCode.NotFound)
        {
            logger.LogInformation("Creating state container {Store}", store);
            Require(await api.MakeContainerAsync(ct), who, $"make container {store.Container} in storage account {store.StorageAccount}");
        }
        else
        {
            Require(container, who, $"read container {store}");
        }

        var read = await api.ListStateBlobsAsync(ct);

        if (read.Succeeded)
            return;

        if (read.Status != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"The blob service answered {(int)read.Status}{read.Said} for state container {store}.");

        if (account.Property("tags", AzureStateStore.PurposeTag) != AzureStateStore.StatePurpose)
        {
            throw new InvalidOperationException(
                $"{Capitalized(who)} may not read state container {store}{read.Said}. Give it Storage Blob Data Contributor "
                + $"on storage account {store.StorageAccount}.");
        }

        await GiveRoleAsync(api, who, ct);
    }

    private async Task<AzureAnswer> MakeAccountAsync(AzureStateStorageApi api, string who, CancellationToken ct)
    {
        var store = api.Store;
        var group = await api.ReadResourceGroupAsync(ct);

        if (group.Status == HttpStatusCode.NotFound)
        {
            logger.LogInformation("Creating state resource group {Group} in {Location}", store.ResourceGroup, store.Location);
            Require(await api.MakeResourceGroupAsync(ct), who, $"make resource group {store.ResourceGroup} in {store.Location}");
        }
        else
        {
            Require(group, who, $"read resource group {store.ResourceGroup}");
        }

        logger.LogInformation("Creating state storage account {Account} in {Location}", store.StorageAccount, store.Location);

        var account = await api.MakeAccountAsync(ct);

        if (account.Code is "StorageAccountAlreadyTaken")
        {
            throw new InvalidOperationException(
                $"The storage account name {store.StorageAccount} is taken in Azure, by another subscription. Name another "
                + "for its state storage on the subscription.");
        }

        Require(account, who, $"make storage account {store.StorageAccount} in {store.Location}");

        // Made in the background: Resource Manager answers at once, and the account is usable once it says Succeeded.
        for (var attempt = 0; account.Property("properties", "provisioningState") != "Succeeded"; attempt++)
        {
            if (attempt == PollAttempts)
            {
                throw new InvalidOperationException(
                    $"Azure had not finished making storage account {store.StorageAccount} after {Waited}. Ask for the work again.");
            }

            await Task.Delay(PollInterval, ct);
            account = await api.ReadAccountAsync(ct);

            if (account.Status != HttpStatusCode.NotFound)
                Require(account, who, $"read storage account {store.StorageAccount}");
        }

        Require(await api.KeepBlobVersionsAsync(ct), who, $"keep blob versions in storage account {store.StorageAccount}");

        return account;
    }

    private async Task GiveRoleAsync(AzureStateStorageApi api, string who, CancellationToken ct)
    {
        var store = api.Store;
        var principal = await api.PrincipalIdAsync(ct)
            ?? throw new InvalidOperationException(
                $"{Capitalized(who)} may not read state container {store}, and its token names no object id to give it a "
                + $"role by. Give it Storage Blob Data Contributor on storage account {store.StorageAccount}.");

        var given = await api.GiveBlobDataContributorAsync(principal, ct);

        if (given.Status == HttpStatusCode.Forbidden)
        {
            throw new InvalidOperationException(
                $"{Capitalized(who)} made state storage {store}, and may not give itself Storage Blob Data Contributor there"
                + $"{given.Said}. Give it that role on storage account {store.StorageAccount}, or a role that may give roles, "
                + "such as Role Based Access Control Administrator.");
        }

        if (!given.Succeeded && given.Code is not "RoleAssignmentExists")
            Require(given, who, $"give itself Storage Blob Data Contributor on storage account {store.StorageAccount}");

        logger.LogInformation("Gave {Who} Storage Blob Data Contributor on {Account}", who, store.StorageAccount);

        // Azure applies a new role over minutes, and the run's own init would be refused meanwhile.
        for (var attempt = 0; attempt < PollAttempts; attempt++)
        {
            await Task.Delay(PollInterval, ct);
            var read = await api.ListStateBlobsAsync(ct);

            if (read.Succeeded)
                return;

            if (read.Status != HttpStatusCode.Forbidden)
                throw new InvalidOperationException($"The blob service answered {(int)read.Status}{read.Said} for state container {store}.");
        }

        throw new InvalidOperationException(
            $"{Capitalized(who)} was given Storage Blob Data Contributor on storage account {store.StorageAccount}, and Azure "
            + $"had not applied it after {Waited}. Ask for the work again.");
    }

    private string Waited => $"{PollInterval.TotalSeconds * PollAttempts / 60:0.#} minutes";

    private static void Require(AzureAnswer answer, string who, string what)
    {
        if (answer.Succeeded)
            return;

        if (answer.RefusedByPolicy)
            throw new InvalidOperationException(PolicyRefusal(answer, what));

        throw new InvalidOperationException(answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
            ? $"{Capitalized(who)} may not {what}{answer.Said}. Give it Contributor on the resource group, or on the subscription."
            : $"Azure answered {(int)answer.Status}{answer.Said} when asked to {what}.");
    }

    /// <summary>
    /// The message for a refusal by a policy on the subscription. It uses Azure's words, and it names the locations the
    /// policy allows when Azure lists them.
    /// </summary>
    /// <remarks>
    /// No role lifts a policy, so the message never says that a role is missing. Azure's own policy
    /// (<c>RequestDisallowedByAzure</c>) limits a subscription, such as a trial or a student's subscription, to the
    /// regions its offer allows. So a location that this policy refuses is changed on the subscription target. For any
    /// other policy assigned to the subscription, Azure's message says what it refuses.
    /// </remarks>
    private static string PolicyRefusal(AzureAnswer answer, string what)
    {
        var said = answer.Message is { Length: > 0 } message ? $": {message.TrimEnd().TrimEnd('.')}." : ".";

        return $"A policy on the subscription refused to {what}{answer.Said}{said}" + answer.AllowedLocations switch
        {
            { Count: > 0 } allowed =>
                $" It allows {string.Join(", ", allowed)}: name one of them as the state location on the subscription.",
            _ when answer.Code is "RequestDisallowedByAzure" =>
                " Name another state location on the subscription: one of the regions the subscription may deploy to, "
                + "which the Azure portal lists when a storage account is made there.",
            _ => string.Empty
        };
    }

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
