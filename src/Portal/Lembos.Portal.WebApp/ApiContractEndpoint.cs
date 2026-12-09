using System.IO.Compression;
using System.Text;
using Lembos.Portal.Components.Reference;
using Microsoft.Net.Http.Headers;

namespace Lembos.Portal.WebApp;

/// <summary>
/// Serves the published API contract to the API reference's console, whose editor completes and checks a query
/// against it.
/// </summary>
/// <remarks>
/// A file the browser fetches and keeps, rather than text sent down the circuit each time the console opens: it is
/// close to half a megabyte. Its address carries its digest, so it is cached until a release changes it. Compressed
/// once, here, because the Portal compresses its static files at publish and nothing else.
/// </remarks>
public static class ApiContractEndpoint
{
    private static readonly Lazy<byte[]> Plain = new(() => Encoding.UTF8.GetBytes(ApiSchema.ContractText));

    private static readonly Lazy<byte[]> Brotli = new(() =>
    {
        using var compressed = new MemoryStream();
        using (var brotli = new BrotliStream(compressed, CompressionLevel.Optimal))
            brotli.Write(Plain.Value);
        return compressed.ToArray();
    });

    public static void MapApiContract(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(ApiSchema.ContractPath, (HttpContext context) =>
            {
                var headers = context.Response.Headers;
                headers.CacheControl = "private, max-age=31536000, immutable";
                headers.Vary = HeaderNames.AcceptEncoding;

                var acceptsBrotli = context.Request.Headers.AcceptEncoding.ToString()
                    .Contains("br", StringComparison.OrdinalIgnoreCase);
                if (!acceptsBrotli)
                    return Results.Bytes(Plain.Value, "application/graphql-schema; charset=utf-8");

                headers.ContentEncoding = "br";
                return Results.Bytes(Brotli.Value, "application/graphql-schema; charset=utf-8");
            })
            .RequireAuthorization();
}
