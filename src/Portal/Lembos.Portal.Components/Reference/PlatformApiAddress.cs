namespace Lembos.Portal.Components.Reference;

/// <summary>Where a person's own tools reach the platform's API, as the Platform API page shows it.</summary>
/// <param name="GraphQLUrl">The public GraphQL endpoint, or null when the installation did not say.</param>
public sealed record PlatformApiAddress(string? GraphQLUrl)
{
    /// <summary>How a tool signs in as the person using it, with the device flow.</summary>
    public const string SignInAsYourselfDocs = "https://lembos.dev/docs/use/access#signing-in-from-a-tool-as-yourself";

    /// <summary>How a pipeline or an integration gets a token as a service account.</summary>
    public const string ServiceAccountDocs = "https://lembos.dev/docs/use/access#obtaining-a-token";

    /// <summary>What the API promises a client, its errors and its limits.</summary>
    public const string ApiDocs = "https://lembos.dev/docs/reference/api";
}
