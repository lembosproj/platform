using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Lembos.Core.Infrastructure;

namespace Lembos.Platform.Worker.Tools.Execution.Sessions;

/// <summary>
/// Where a subscription keeps its levels' state, and every name: the subscription's own names, or the platform's names
/// where it named none (ADR011).
/// </summary>
/// <remarks>
/// The subscription always decides the location. The platform's names are fixed per subscription, so every run finds
/// the storage that the first run made. The storage account's name is global across Azure, and a name made for each
/// subscription is one that no other subscription takes first.
/// </remarks>
internal sealed record AzureStateStore(
    string SubscriptionId,
    string ResourceGroup,
    string StorageAccount,
    string Container,
    string Location)
{
    public const string DefaultResourceGroup = "lembos-tfstate";
    public const string DefaultContainer = "tfstate";

    /// <summary>
    /// The tag that storage made by the platform carries. It also marks the storage on which the platform may give a
    /// run's identity a role.
    /// </summary>
    public const string PurposeTag = "lembos:purpose";
    public const string StatePurpose = "state";

    public static AzureStateStore Of(
        string subscriptionId, string location, string? resourceGroup, string? storageAccount, string? container) =>
        new(subscriptionId,
            resourceGroup ?? DefaultResourceGroup,
            storageAccount ?? AccountFor(subscriptionId),
            container ?? DefaultContainer,
            location);

    /// <summary>
    /// 24 characters, the most that Azure allows: <c>lembostf</c> and the start of the subscription's digest.
    /// </summary>
    public static string AccountFor(string subscriptionId) =>
        "lembostf" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(subscriptionId.ToLowerInvariant())))[..16];

    public string ResourceGroupPath => $"/subscriptions/{SubscriptionId}/resourceGroups/{ResourceGroup}";

    public string AccountPath => $"{ResourceGroupPath}/providers/Microsoft.Storage/storageAccounts/{StorageAccount}";

    public override string ToString() => $"{StorageAccount}/{Container}";
}

/// <summary>What Azure answered: its status, and the error code it gave, if any.</summary>
internal sealed record AzureAnswer(HttpStatusCode Status, string Body)
{
    public bool Succeeded => (int)Status is >= 200 and < 300;

    /// <summary>Resource Manager's error code, such as <c>AuthorizationFailed</c>, or the blob service's.</summary>
    public string? Code
    {
        get
        {
            try
            {
                using var read = JsonDocument.Parse(Body);
                return read.RootElement.TryGetProperty("error", out var error)
                       && error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                    ? code.GetString()
                    : null;
            }
            catch (JsonException)
            {
                // The blob service answers in XML, and its code is in an element of that name.
                var start = Body.IndexOf("<Code>", StringComparison.Ordinal);
                var end = Body.IndexOf("</Code>", StringComparison.Ordinal);
                return start >= 0 && end > start ? Body[(start + 6)..end] : null;
            }
        }
    }

    /// <summary>A string property of the answer's <c>properties</c>, or of a tag.</summary>
    public string? Property(string section, string name)
    {
        try
        {
            using var read = JsonDocument.Parse(Body);
            return read.RootElement.TryGetProperty(section, out var values)
                   && values.ValueKind == JsonValueKind.Object
                   && values.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The code in brackets, as a message quotes it. Empty when Azure gave no code.</summary>
    public string Said => Code is { } code ? $" ({code})" : string.Empty;

    /// <summary>
    /// Whether a policy on the subscription refused the call: Azure's own policy for its offer, or one assigned there.
    /// </summary>
    public bool RefusedByPolicy => Code is "RequestDisallowedByAzure" or "RequestDisallowedByPolicy";

    /// <summary>Resource Manager's error message, as Azure words it; null where it gave none.</summary>
    public string? Message
    {
        get
        {
            try
            {
                using var read = JsonDocument.Parse(Body);
                return read.RootElement.TryGetProperty("error", out var error)
                       && error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                    ? message.GetString()
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The locations a policy that refused the call allows, where its answer lists them; empty where it does not.
    /// </summary>
    /// <remarks>
    /// A policy's refusal may carry what it evaluated: the request's <c>location</c> against the locations it allows.
    /// Or it may carry the parameter it was assigned with, <c>listOfAllowedLocations</c>. Neither is promised, and
    /// either may be at any depth of the error, so both are looked for throughout it.
    /// </remarks>
    public IReadOnlyList<string> AllowedLocations
    {
        get
        {
            try
            {
                using var read = JsonDocument.Parse(Body);
                var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                Collect(read.RootElement, found);
                return [.. found];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }

    private static void Collect(JsonElement element, ISet<string> found)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                Collect(item, found);

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
            return;

        var onLocation = (element.TryGetProperty("path", out var path) && IsLocation(path))
                         || (element.TryGetProperty("expression", out var expression) && IsLocation(expression));

        if (onLocation && element.TryGetProperty("targetValue", out var allowed))
            AddStrings(allowed, found);

        if (element.TryGetProperty("listOfAllowedLocations", out var parameter)
            && parameter.ValueKind == JsonValueKind.Object && parameter.TryGetProperty("value", out var value))
        {
            AddStrings(value, found);
        }

        foreach (var property in element.EnumerateObject())
            Collect(property.Value, found);
    }

    private static bool IsLocation(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), "location", StringComparison.OrdinalIgnoreCase);

    private static void AddStrings(JsonElement value, ISet<string> found)
    {
        if (value.ValueKind != JsonValueKind.Array)
            return;

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } location)
                found.Add(location);
        }
    }
}

/// <summary>
/// The calls the worker makes about a state store: Resource Manager for the resource group, the storage account and its
/// container, and the blob service for what a run itself reads.
/// </summary>
/// <remarks>
/// Every call is signed in as the run is, so what it may do here is what the run may do. No storage account key is ever
/// asked for: the blob service is reached with an Entra token (ADR011).
/// </remarks>
internal sealed class AzureStateStorageApi
{
    private const string StorageApiVersion = "2023-05-01";
    private const string ResourceGroupApiVersion = "2021-04-01";
    private const string RoleAssignmentApiVersion = "2022-04-01";
    private const string BlobApiVersion = "2023-11-03";

    /// <summary>
    /// Storage Blob Data Contributor, which reads, writes and leases a state blob. The id is the same in every cloud.
    /// </summary>
    public const string BlobDataContributor = "ba92f5b4-2d11-453d-a403-e96b0029c9fe";

    private readonly HttpClient _client;
    private readonly TokenCredential _credential;
    private readonly string _resourceManager;
    private readonly string _blobService;
    private readonly string _storageScope;

    private AzureStateStorageApi(
        HttpClient client, TokenCredential credential, AzureStateStore store, string resourceManager, string blobService,
        string storageScope)
    {
        _client = client;
        _credential = credential;
        Store = store;
        _resourceManager = resourceManager.TrimEnd('/');
        _blobService = blobService.TrimEnd('/');
        _storageScope = storageScope;
    }

    /// <summary>
    /// The calls for <paramref name="store"/>, in its cloud or at an emulator. An emulator serves Resource Manager and
    /// every account's blobs at its own address, with each account's blobs under the account's name.
    /// </summary>
    public static AzureStateStorageApi For(
        HttpClient client, TokenCredential credential, AzureStateStore store, AzureCloud cloud, string? emulatorUrl)
    {
        if (emulatorUrl is { } emulator)
        {
            return new AzureStateStorageApi(
                client, credential, store, emulator, $"{emulator.TrimEnd('/')}/{store.StorageAccount}",
                AzureSignIn.ScopeOf("https://storage.azure.com"));
        }

        var blobService = $"https://{store.StorageAccount}.blob.{cloud.StorageSuffix()}";

        // The account's own audience, which every cloud accepts for its blobs.
        return new AzureStateStorageApi(
            client, credential, store, cloud.ResourceManagerUrl(), blobService, AzureSignIn.ScopeOf(blobService));
    }

    public AzureStateStore Store { get; }

    /// <summary>Where the blob service answers for the container.</summary>
    public string ContainerUrl => $"{_blobService}/{Store.Container}";

    public Task<AzureAnswer> ReadResourceGroupAsync(CancellationToken ct) =>
        ManageAsync(HttpMethod.Get, Store.ResourceGroupPath, ResourceGroupApiVersion, null, ct);

    public Task<AzureAnswer> MakeResourceGroupAsync(CancellationToken ct) =>
        ManageAsync(HttpMethod.Put, Store.ResourceGroupPath, ResourceGroupApiVersion,
            new { location = Store.Location, tags = Tags }, ct);

    public Task<AzureAnswer> ReadAccountAsync(CancellationToken ct) =>
        ManageAsync(HttpMethod.Get, Store.AccountPath, StorageApiVersion, null, ct);

    /// <summary>
    /// Makes a storage account that takes no key and serves nothing in public. A run reaches it with an Entra token, so
    /// a key would only be one more way in.
    /// </summary>
    public Task<AzureAnswer> MakeAccountAsync(CancellationToken ct) =>
        ManageAsync(HttpMethod.Put, Store.AccountPath, StorageApiVersion,
            new
            {
                location = Store.Location,
                kind = "StorageV2",
                sku = new { name = "Standard_LRS" },
                tags = Tags,
                properties = new
                {
                    allowSharedKeyAccess = false,
                    allowBlobPublicAccess = false,
                    minimumTlsVersion = "TLS1_2",
                    supportsHttpsTrafficOnly = true
                }
            },
            ct);

    /// <summary>
    /// Turns on blob versions and a week of soft delete, because state is the record of what exists. An overwrite or a
    /// delete that goes wrong, with no earlier version, leaves resources running that nothing knows about.
    /// </summary>
    public Task<AzureAnswer> KeepBlobVersionsAsync(CancellationToken ct) =>
        ManageAsync(HttpMethod.Put, $"{Store.AccountPath}/blobServices/default", StorageApiVersion,
            new
            {
                properties = new
                {
                    isVersioningEnabled = true,
                    deleteRetentionPolicy = new { enabled = true, days = 7 }
                }
            },
            ct);

    public Task<AzureAnswer> ReadContainerAsync(CancellationToken ct) =>
        ManageAsync(HttpMethod.Get, ContainerPath, StorageApiVersion, null, ct);

    public Task<AzureAnswer> MakeContainerAsync(CancellationToken ct) =>
        ManageAsync(HttpMethod.Put, ContainerPath, StorageApiVersion, new { properties = new { publicAccess = "None" } }, ct);

    /// <summary>
    /// Gives <paramref name="principalId"/> Storage Blob Data Contributor on the account, under a name fixed by the
    /// account and the principal. So asking again finds the assignment rather than making a second one.
    /// </summary>
    public Task<AzureAnswer> GiveBlobDataContributorAsync(string principalId, CancellationToken ct) =>
        ManageAsync(HttpMethod.Put,
            $"{Store.AccountPath}/providers/Microsoft.Authorization/roleAssignments/{AssignmentName(Store, principalId)}",
            RoleAssignmentApiVersion,
            new
            {
                properties = new
                {
                    roleDefinitionId =
                        $"/subscriptions/{Store.SubscriptionId}/providers/Microsoft.Authorization/roleDefinitions/{BlobDataContributor}",
                    principalId,
                    // Said, so an identity made moments ago is not refused before Entra has spread it.
                    principalType = "ServicePrincipal"
                }
            },
            ct);

    /// <summary>
    /// Lists the container's blobs, as a run's backend first lists them for its workspaces: from the blob service, with
    /// a token for it.
    /// </summary>
    /// <remarks>
    /// Listing blobs is a data action, which Storage Blob Data Contributor grants and no role over the account does.
    /// Reading the container's properties is not a data action: Contributor alone allows it. So a run that could read
    /// the properties could still be refused at <c>init</c>.
    /// </remarks>
    public async Task<AzureAnswer> ListStateBlobsAsync(CancellationToken ct)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext([_storageScope]), ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ContainerUrl}?restype=container&comp=list&maxresults=1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Add("x-ms-version", BlobApiVersion);

        using var response = await _client.SendAsync(request, ct);
        return new AzureAnswer(response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// The object id of whoever the run signs in as, which is the id that a role is given to. It is the <c>oid</c> of
    /// the run's token for the blob service, read without a call to Microsoft Graph.
    /// </summary>
    public async Task<string?> PrincipalIdAsync(CancellationToken ct)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext([_storageScope]), ct);
        var parts = token.Token.Split('.');

        if (parts.Length != 3)
            return null;

        try
        {
            using var claims = JsonDocument.Parse(Base64Url(parts[1]));
            return claims.RootElement.TryGetProperty("oid", out var oid) && oid.ValueKind == JsonValueKind.String
                ? oid.GetString()
                : null;
        }
        catch (Exception error) when (error is JsonException or FormatException)
        {
            return null;
        }
    }

    private static readonly Dictionary<string, string> Tags = new() { [AzureStateStore.PurposeTag] = AzureStateStore.StatePurpose };

    private string ContainerPath => $"{Store.AccountPath}/blobServices/default/containers/{Store.Container}";

    /// <summary>
    /// A role assignment's name, fixed by the storage account and the principal that it gives the role to.
    /// </summary>
    internal static string AssignmentName(AzureStateStore store, string principalId)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{store.AccountPath}|{principalId}|{BlobDataContributor}"));
        return new Guid(digest.AsSpan(0, 16)).ToString();
    }

    private async Task<AzureAnswer> ManageAsync(
        HttpMethod method, string path, string apiVersion, object? body, CancellationToken ct)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext([AzureSignIn.ScopeOf(_resourceManager)]), ct);

        using var request = new HttpRequestMessage(method, $"{_resourceManager}{path}?api-version={apiVersion}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Accept.ParseAdd("application/json");

        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        using var response = await _client.SendAsync(request, ct);
        return new AzureAnswer(response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private static byte[] Base64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '='));
    }
}
