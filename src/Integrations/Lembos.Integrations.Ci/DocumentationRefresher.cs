using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Integrations.Ci;

/// <summary>Asks for the documentation a push touched to be read again.</summary>
internal static class DocumentationRefresher
{
    private const int Attempts = 3;

    /// <returns>How many reads the platform asked for; zero when the push touched no documentation.</returns>
    public static async Task<int> RefreshAsync(
        PlatformConnection connection,
        DocumentationRefresh push,
        ChangedFiles changed,
        HttpMessageHandler? transport,
        CancellationToken cancellationToken)
    {
        // The platform takes an empty list for files that are not known, and would read everything on the ref.
        if (changed is { WhyUnknown: null, Paths.Count: 0 })
            return 0;

        await using var session = await PlatformSession.OpenAsync(connection, transport, cancellationToken);

        for (var attempt = 1; ; attempt++)
        {
            var result = await session.Orchestrator.RefreshPipelineDocumentation.ExecuteAsync(
                new RefreshDocumentationOnPushInput
                {
                    Repository = push.Repository,
                    Ref = push.Ref,
                    ChangedPaths = changed.Paths
                },
                cancellationToken);

            var refused = $"The platform refused to read the documentation in {push.Repository} again";
            PlatformSession.ThrowOnErrors(result, refused);

            // A read that starts or ends at the same moment changes the same documentation, which is no fault of the
            // pipeline's. Asking again is safe: it adds no second read.
            if (attempt < Attempts && IsConcurrency(result.Data?.RefreshDocumentationOnPush))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken);
                continue;
            }

            PlatformSession.ThrowOnRefusal(result.Data?.RefreshDocumentationOnPush, refused);

            return result.Data?.RefreshDocumentationOnPush.Reads
                   ?? throw new PipelineFailure("The platform took the push but did not say what it reads.");
        }
    }

    private static bool IsConcurrency(IPayloadErrors? payload) =>
        payload?.Errors.OfType<IErrorMessage>().Any(error => error.__typename == "ConcurrencyError") == true;
}
