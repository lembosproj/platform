using System.Text.Json;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Versioning;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Lembos.Orchestrator.Application.Catalog.Apis;

/// <summary>
/// The full readiness of a specification draft: the aggregate's reading, and the document's own validation. The
/// validation checks that an inline document parses as the format it says it is.
/// </summary>
/// <remarks>
/// This check is here, not on the aggregate, because the parsers do not belong to the domain. The publish commands and
/// the query share this one check, so the band and a refusal come from the same reading (ADR017).
/// <para>
/// Only JSON and YAML are parsed, and only when the version's content type names them. A protobuf file, a GraphQL
/// schema or a WSDL is kept as it was written, and its own tools decide whether it parses. A linked document is read
/// from where it lives each time it is shown, so the platform holds nothing of it to parse.
/// </para>
/// </remarks>
internal static class ApiReadinessCheck
{
    public static DraftReadiness Assess(Api api, ApiSpecVersion version)
    {
        var readiness = api.ReadinessOf(version);

        return version.Content is { Length: > 0 } content && ParseProblem(content, version.ContentType) is { } problem
            ? readiness.With([new ReadinessItem(ApiSections.Document, ReadinessStatus.Blocked, problem)])
            : readiness;
    }

    private static string? ParseProblem(string content, string? contentType)
    {
        if (contentType is null)
            return null;

        if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var _ = JsonDocument.Parse(content);
                return null;
            }
            catch (JsonException error)
            {
                return $"It does not parse as JSON: {error.Message}";
            }
        }

        if (contentType.Contains("yaml", StringComparison.OrdinalIgnoreCase)
            || contentType.Contains("yml", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                new YamlStream().Load(new StringReader(content));
                return null;
            }
            catch (YamlException error)
            {
                return $"It does not parse as YAML, at line {error.Start.Line}: {error.Message}";
            }
        }

        return null;
    }
}

/// <summary>
/// The status of each section of a draft specification version, and so whether the version can be published. Null for
/// a version that is not a draft, which has nothing left to decide.
/// </summary>
[RequiresPermission(PermissionNames.CatalogApisRead)]
public sealed record GetApiSpecVersionReadinessQuery(Guid VersionId)
    : IQuery<GetApiSpecVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>;

internal sealed class GetApiSpecVersionReadinessQueryHandler(IApiReader apis)
    : IRequestHandler<GetApiSpecVersionReadinessQuery, ValueTask<IReadOnlyList<ReadinessSectionDto>?>>
{
    public async ValueTask<IReadOnlyList<ReadinessSectionDto>?> Handle(
        GetApiSpecVersionReadinessQuery request,
        CancellationToken cancellationToken)
    {
        var found = await apis.GetSpecVersionByIdAsync(request.VersionId, cancellationToken)
                    ?? throw new NotFoundException("API Version", request.VersionId);

        if (found.Status != VersionStatus.Draft)
            return null;

        var api = await apis.GetAsync(found.OwnerEntityId, cancellationToken)
                  ?? throw new NotFoundException(ApiHandlers.EntityType, found.OwnerEntityId);

        // The aggregate's own instance, so the reading is of the version it holds.
        return ReadinessSectionDto.From(ApiReadinessCheck.Assess(api, api.FindVersion(request.VersionId)!));
    }
}
