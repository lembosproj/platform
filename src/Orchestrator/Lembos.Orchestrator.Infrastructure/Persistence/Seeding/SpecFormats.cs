using Lembos.Core.Catalog;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>
/// What form each type of API contract is written in, derived from the type rather than declared per API.
/// </summary>
internal static class SpecFormats
{
    public static string ExtensionFor(ApiType type) => type switch
    {
        ApiType.OpenApi or ApiType.AsyncApi => ".yaml",
        ApiType.GraphQL => ".graphql",
        ApiType.GRPC => ".proto",
        ApiType.SOAP => ".wsdl",
        _ => ".txt"
    };

    /// <summary>What the document is, for the reader and for whatever renders it.</summary>
    /// <remarks>
    /// The Portal's explorer understands only OpenAPI. Everything else is labelled with this and linked, so it is
    /// chosen to read well in a heading rather than to be an exact media type.
    /// </remarks>
    public static string ContentTypeFor(ApiType type) => type switch
    {
        ApiType.OpenApi => "application/vnd.oai.openapi+yaml",
        ApiType.AsyncApi => "application/vnd.aai.asyncapi+yaml",
        ApiType.GraphQL => "application/graphql",
        ApiType.GRPC => "text/x-protobuf",
        ApiType.SOAP => "application/wsdl+xml",
        _ => "text/plain"
    };
}
