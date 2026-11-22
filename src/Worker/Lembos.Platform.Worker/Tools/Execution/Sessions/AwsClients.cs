using Amazon.Runtime;
using Amazon.Runtime.Credentials;
using Lembos.Core.Infrastructure;

namespace Lembos.Platform.Worker.Tools.Execution.Sessions;

/// <summary>
/// Turns an issued AWS session into what an AWS SDK client needs: credentials, and where to send its calls.
/// </summary>
/// <remarks>
/// Shared by everything that calls AWS directly rather than through Terraform, such as bootstrapping a state backend
/// and checking a target's connection. So the two cannot disagree about what an ambient session or an emulated
/// account means.
/// </remarks>
internal static class AwsClients
{
    /// <summary>
    /// The commercial partition's region: where a client signs for an AWS session that names no partition of its own.
    /// </summary>
    public static string CommercialRegion => AwsPartition.Aws.DefaultRegion();

    /// <summary>
    /// The session's credentials, or the worker's own when the session carried none.
    /// </summary>
    /// <remarks>
    /// An ambient credential issues no keys on purpose, because the worker's instance profile or IRSA is the
    /// credential. So falling back to the default chain is what that session <em>means</em>. It is not a failure to
    /// supply one.
    /// </remarks>
    public static AWSCredentials Credentials(AwsSession session) => session.Keys switch
    {
        null => DefaultAWSCredentialsIdentityResolver.GetCredentials(),
        { SessionToken: { } token } keys => new SessionAWSCredentials(keys.AccessKeyId, keys.SecretAccessKey, token),
        var keys => new BasicAWSCredentials(keys.AccessKeyId, keys.SecretAccessKey)
    };

    /// <summary>
    /// Points a client at the emulator when there is one, and at the region otherwise.
    /// </summary>
    /// <remarks>
    /// The same rule that the provider block follows. An emulator is what marks an emulated account. A client left
    /// alone would call the real service with credentials that, for a real account, would work. A partition other
    /// than the commercial one is not an emulator: its region is enough for the SDK to find its endpoints.
    /// </remarks>
    public static void Point(ClientConfig config, string? emulatorUrl, string region)
    {
        if (emulatorUrl is { } endpoint)
        {
            config.ServiceURL = endpoint;
            config.AuthenticationRegion = region;
        }
        else
        {
            config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(region);
        }
    }
}
