using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;

namespace Lembos.Identity.Server.Endpoints;

internal static partial class AdminEndpoints
{
    internal sealed record DirectoryStatusRequest(string Provider, bool Healthy, string? Message);

    /// <summary>Records how the directory's last read went (ADR010).</summary>
    internal static async Task<IResult> RecordDirectoryStatusAsync(
        [FromBody] DirectoryStatusRequest request,
        [FromServices] ApplicationDbContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Provider) || request.Provider.Length > 64)
            return Results.Problem("A provider of at most 64 characters is required.", statusCode: StatusCodes.Status400BadRequest);

        var now = DateTimeOffset.UtcNow;
        var status = await context.DirectoryStatuses.FindAsync(request.Provider);

        if (status is null)
        {
            status = new DirectoryStatus { Provider = request.Provider };
            context.DirectoryStatuses.Add(status);
        }

        status.Healthy = request.Healthy;
        status.Message = request.Healthy ? null : request.Message is { Length: > 2000 } message ? message[..2000] : request.Message;
        status.ReadAt = now;

        if (request.Healthy)
            status.LastHealthyAt = now;

        await context.SaveChangesAsync();
        return Results.NoContent();
    }
}
