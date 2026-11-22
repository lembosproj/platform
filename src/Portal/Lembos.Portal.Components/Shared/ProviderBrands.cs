using Lembos.Components.Icons;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Finds the mark of the vendor or standard that a value shown in the Portal refers to.
/// </summary>
/// <remarks>
/// One table for every vocabulary rather than one per list, because the vocabularies name the same vendors in
/// different words. For example, a target's provider is <c>aws</c>, its type is <c>AwsAccount</c>, and the credential
/// it names is <c>AwsRole</c>. The lookup ignores case and separators, so a generated enum's <c>ToString</c>, a read
/// model's string and a filter's argument all find the same mark. It returns null for anything without a mark, and
/// the caller then draws its own concept glyph.
/// </remarks>
public static class ProviderBrands
{
    public static Brand? Of(string? value) => Normalised(value) switch
    {
        "aws" or "awsaccount" or "awsrole" or "awsaccesskey" or "awsambient" => LembosBrands.Aws,
        "azure" or "azuresubscription" or "azureserviceprincipal" or "azureambient" => LembosBrands.Azure,
        "gcp" or "gcpproject" or "gcpserviceaccountkey" or "gcpimpersonation" or "gcpambient" => LembosBrands.GoogleCloud,
        "kubernetes" or "kubernetescluster" or "kubeconfig" or "kubetoken" or "kubeclientcertificate" =>
            LembosBrands.Kubernetes,
        "cloudflare" or "cloudflareaccount" or "cloudflareapitoken" => LembosBrands.Cloudflare,
        "terraform" => LembosBrands.Terraform,
        "opentofu" or "tofu" => LembosBrands.OpenTofu,
        "helm" or "helmchart" => LembosBrands.Helm,
        "git" or "httpstoken" or "sshkey" => LembosBrands.Git,
        "oci" or "ociimage" => LembosBrands.Oci,
        "github" or "githubapp" => LembosBrands.GitHub,
        "gitlab" or "gitlabtoken" => LembosBrands.GitLab,
        "microsoft" or "entra" or "entraapp" => LembosBrands.Microsoft,
        "okta" or "oktatoken" => LembosBrands.Okta,
        "google" => LembosBrands.Google,
        "auth0" => LembosBrands.Auth0,
        "slack" or "slackapp" => LembosBrands.Slack,
        "teams" or "teamsbot" => LembosBrands.Teams,
        "openapi" => LembosBrands.OpenApi,
        "asyncapi" => LembosBrands.AsyncApi,
        "graphql" => LembosBrands.GraphQL,
        "grpc" => LembosBrands.Grpc,
        "soap" => LembosBrands.Soap,
        _ => null
    };

    public static Brand? Of<TEnum>(TEnum value) where TEnum : struct, Enum => Of(value.ToString());

    /// <summary>
    /// A value that names a vendor or standard, spelled the way its owner spells it: <c>aws</c> as AWS, <c>Oci</c> as
    /// OCI, <c>GRPC</c> as gRPC. Use it only for values that are the name. A type such as <c>AwsAccount</c> says more
    /// than whose it is, and would lose that extra meaning.
    /// </summary>
    public static string NameOf(string value) => Of(value)?.Name ?? value;

    public static string NameOf<TEnum>(TEnum value) where TEnum : struct, Enum => NameOf(value.ToString());

    private static string Normalised(string? value) =>
        value is null ? string.Empty : value.Replace("_", "").Replace("-", "").ToLowerInvariant();
}
