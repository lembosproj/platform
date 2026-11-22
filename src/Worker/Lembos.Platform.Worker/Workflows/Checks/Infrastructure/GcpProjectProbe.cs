using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>Reads a GCP project from Resource Manager, or its emulator, signed in as a run signs in (ADR018).</summary>
/// <remarks>Version 1 of Resource Manager, which Google still serves and Floci-GCP serves alone.</remarks>
internal static class GcpProjectProbe
{
    public static async Task<ProbeResult> CheckAsync(
        HttpClient client,
        string token,
        string who,
        GcpProjectPlace project,
        CancellationToken ct)
    {
        var resourceManager = project.EmulatorUrl?.TrimEnd('/') ?? $"https://cloudresourcemanager.{project.UniverseDomain}";

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"{resourceManager}/v1/projects/{Uri.EscapeDataString(project.ProjectId)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException unanswered)
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"Resource Manager did not answer: {unanswered.Message}");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            var said = GoogleError(body) is { } message ? $": {message}" : $" ({(int)response.StatusCode})";

            return response.StatusCode switch
            {
                HttpStatusCode.OK => Answered(body, who, project),
                HttpStatusCode.Unauthorized => new ProbeResult(
                    VerificationStatus.Unauthorized, $"Google refused {who}'s token{said}."),
                HttpStatusCode.Forbidden => new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"{Capitalized(who)} may not read project {project.ProjectId}, or it does not exist: Google answers both "
                    + $"alike{said}. Give {who} a role on the project that reads it, such as Browser or Viewer."),
                HttpStatusCode.NotFound => new ProbeResult(
                    VerificationStatus.Misconfigured, $"Google knows no project {project.ProjectId}{said}."),
                _ => new ProbeResult(
                    VerificationStatus.Misconfigured, $"Resource Manager answered {(int)response.StatusCode} for {project.ProjectId}{said}.")
            };
        }
    }

    /// <summary>The project as Google answered it: reachable while it is active, named as its owner named it.</summary>
    private static ProbeResult Answered(string body, string who, GcpProjectPlace project)
    {
        using var read = JsonDocument.Parse(body);
        var name = Text(read.RootElement, "name") ?? project.ProjectId;
        var state = Text(read.RootElement, "lifecycleState");

        return state is null or "ACTIVE"
            ? new ProbeResult(VerificationStatus.Reachable, $"Google let {who} into the project {name}.")
            : new ProbeResult(
                VerificationStatus.Misconfigured,
                $"Project {project.ProjectId} is {state.Replace('_', ' ').ToLowerInvariant()}: nothing can be built in it.");
    }

    private static string? Text(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Google's error message, which carries no secret; null where its answer has none.</summary>
    private static string? GoogleError(string body)
    {
        try
        {
            using var read = JsonDocument.Parse(body);
            return read.RootElement.TryGetProperty("error", out var error)
                   && error.ValueKind == JsonValueKind.Object
                   && error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                ? message.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
