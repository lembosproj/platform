namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The closed set of API types, spelled the way the domain serialises them.
/// </summary>
/// <remarks>
/// The names are kept in one place, not at each dropdown and each filter. The strings are the enum's own
/// <c>ToString</c> form (<c>OpenApi</c>, not <c>openapi</c>), because the read model writes that form and the filter
/// compares against it. A lower-cased spelling would parse when it comes in and match nothing when it goes out. That
/// looks like a filter that found no rows, not like a filter that was written wrongly.
/// </remarks>
public static class ApiTypes
{
    public const string OpenApi = "OpenApi";
    public const string AsyncApi = "AsyncApi";
    public const string GraphQL = "GraphQL";
    public const string Grpc = "GRPC";
    public const string Soap = "SOAP";

    public static IReadOnlyList<string> All { get; } = [OpenApi, AsyncApi, GraphQL, Grpc, Soap];
}
