namespace Lembos.Core.Infrastructure;

/// <summary>Which of Azure's national clouds a subscription is in (ADR011).</summary>
/// <remarks>
/// Each has its own Resource Manager and its own Entra sign-in, so it is a cloud to name, not an endpoint to override.
/// <c>azurerm</c> takes it as its <c>environment</c>.
/// </remarks>
public enum AzureCloud
{
    /// <summary>The global cloud — <c>public</c>.</summary>
    Public = 1,

    /// <summary>Azure Government — <c>usgovernment</c>.</summary>
    UsGovernment = 2,

    /// <summary>Azure operated by 21Vianet — <c>china</c>.</summary>
    China = 3
}

/// <summary>What each cloud is called where a provider names it.</summary>
public static class AzureClouds
{
    /// <summary>The cloud as <c>azurerm</c>'s <c>environment</c> writes it.</summary>
    public static string Token(this AzureCloud cloud) => cloud switch
    {
        AzureCloud.Public => "public",
        AzureCloud.UsGovernment => "usgovernment",
        AzureCloud.China => "china",
        _ => throw new ArgumentOutOfRangeException(nameof(cloud), cloud, null)
    };

    /// <summary>
    /// Where the cloud's Resource Manager answers. A subscription is read from it and built through it.
    /// </summary>
    public static string ResourceManagerUrl(this AzureCloud cloud) => cloud switch
    {
        AzureCloud.Public => "https://management.azure.com",
        AzureCloud.UsGovernment => "https://management.usgovcloudapi.net",
        AzureCloud.China => "https://management.chinacloudapi.cn",
        _ => throw new ArgumentOutOfRangeException(nameof(cloud), cloud, null)
    };

    /// <summary>
    /// What follows a storage account's name and service in its cloud's addresses: <c>{account}.blob.{suffix}</c>.
    /// </summary>
    public static string StorageSuffix(this AzureCloud cloud) => cloud switch
    {
        AzureCloud.Public => "core.windows.net",
        AzureCloud.UsGovernment => "core.usgovcloudapi.net",
        AzureCloud.China => "core.chinacloudapi.cn",
        _ => throw new ArgumentOutOfRangeException(nameof(cloud), cloud, null)
    };

    /// <summary>Where the cloud's Entra signs an app or an identity in.</summary>
    public static string SignInUrl(this AzureCloud cloud) => cloud switch
    {
        AzureCloud.Public => "https://login.microsoftonline.com",
        AzureCloud.UsGovernment => "https://login.microsoftonline.us",
        AzureCloud.China => "https://login.chinacloudapi.cn",
        _ => throw new ArgumentOutOfRangeException(nameof(cloud), cloud, null)
    };

    /// <summary>
    /// A cloud by its name here or the provider's token — <c>UsGovernment</c> or <c>usgovernment</c>.
    /// </summary>
    public static bool TryParse(string? value, out AzureCloud cloud)
    {
        foreach (var candidate in Enum.GetValues<AzureCloud>())
        {
            if (string.Equals(value?.Trim(), candidate.ToString(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(value?.Trim(), candidate.Token(), StringComparison.Ordinal))
            {
                cloud = candidate;
                return true;
            }
        }

        cloud = default;
        return false;
    }

    /// <summary>Every cloud, as the provider writes it. A refusal lists these.</summary>
    public static string Accepted => string.Join(", ", Enum.GetValues<AzureCloud>().Select(each => each.Token()));
}
