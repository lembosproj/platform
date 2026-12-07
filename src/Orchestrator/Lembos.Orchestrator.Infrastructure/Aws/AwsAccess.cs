using Amazon;
using Amazon.Runtime;
using Amazon.Runtime.Credentials;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;

namespace Lembos.Orchestrator.Infrastructure.Aws;

internal enum AwsAccessMethod
{
    /// <summary>What this process runs as, such as an instance profile or IRSA, found by the SDK.</summary>
    Ambient,

    StaticKeys,

    /// <summary>A role assumed through STS, from the static keys where given, else the ambient identity.</summary>
    AssumeRole
}

/// <summary>
/// Where an AWS API is, and who the Orchestrator is to it. The session broker and the transcript store both build
/// their clients from it, and share no credential (ADR011, ADR013).
/// </summary>
/// <param name="SessionName">The name of an assumed role's session, which CloudTrail shows the account's owner.</param>
/// <param name="EndpointUrl">
/// An endpoint that is not AWS, such as an emulator or MinIO. STS is asked there too: a role assumed against real AWS
/// would authenticate to one place and act on another.
/// </param>
internal sealed record AwsAccess(
    AwsAccessMethod Method,
    string SessionName,
    string? Region = null,
    string? EndpointUrl = null,
    string? AccessKeyId = null,
    string? SecretAccessKey = null,
    string? SessionToken = null,
    string? RoleArn = null,
    string? ExternalId = null)
{
    /// <summary>The region a client signs for when none is given, and the global STS endpoint's region.</summary>
    public const string DefaultRegion = "us-east-1";

    /// <summary>
    /// Credentials for a long-lived client. An assumed role renews itself before it expires, so a client built once
    /// keeps working for as long as the process runs.
    /// </summary>
    public AWSCredentials Credentials() => Method switch
    {
        AwsAccessMethod.AssumeRole => new AssumedRoleCredentials(this),
        _ => Base()
    };

    /// <summary>Assumes the role once, for <paramref name="lifetime"/>, as a step's own session.</summary>
    public async Task<Credentials> AssumeAsync(TimeSpan lifetime, CancellationToken ct)
    {
        if (Method is not AwsAccessMethod.AssumeRole || string.IsNullOrWhiteSpace(RoleArn))
            throw new InvalidOperationException("Only a role can be assumed, and this access names none.");

        var config = new AmazonSecurityTokenServiceConfig();
        Point(config);

        using var sts = new AmazonSecurityTokenServiceClient(Base(), config);

        var response = await sts.AssumeRoleAsync(
            new AssumeRoleRequest
            {
                RoleArn = RoleArn,
                RoleSessionName = SessionName,
                ExternalId = string.IsNullOrWhiteSpace(ExternalId) ? null : ExternalId,
                // STS's own bounds: fifteen minutes to twelve hours, and a role may allow less than the top.
                DurationSeconds = (int)Math.Clamp(lifetime.TotalSeconds, 900, 43200)
            },
            ct);

        return response.Credentials;
    }

    /// <summary>Points a client at the endpoint, or at the region's AWS endpoint where there is none.</summary>
    /// <remarks>
    /// It signs for the region either way: an endpoint from the environment, <c>AWS_ENDPOINT_URL</c>, would otherwise
    /// make the SDK sign for the environment's default region rather than this one.
    /// </remarks>
    public void Point(ClientConfig config)
    {
        var region = string.IsNullOrWhiteSpace(Region) ? DefaultRegion : Region;

        if (!string.IsNullOrWhiteSpace(EndpointUrl))
            config.ServiceURL = EndpointUrl;
        else
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(region);

        config.AuthenticationRegion = region;
    }

    /// <summary>
    /// The identity everything starts from: the keys where given, otherwise what this process runs as. A role is
    /// assumed from it, so rotating the base is enough to rotate every role reached through it.
    /// </summary>
    private AWSCredentials Base() =>
        string.IsNullOrWhiteSpace(AccessKeyId)
            ? DefaultAWSCredentialsIdentityResolver.GetCredentials()
            : string.IsNullOrWhiteSpace(SessionToken)
                ? new BasicAWSCredentials(AccessKeyId, SecretAccessKey)
                : new SessionAWSCredentials(AccessKeyId, SecretAccessKey, SessionToken);

    /// <summary>A role, assumed again whenever the last session nears its end.</summary>
    private sealed class AssumedRoleCredentials(AwsAccess access) : RefreshingAWSCredentials
    {
        private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

        protected override CredentialsRefreshState GenerateNewCredentials() =>
            GenerateNewCredentialsAsync().GetAwaiter().GetResult();

        protected override async Task<CredentialsRefreshState> GenerateNewCredentialsAsync()
        {
            var assumed = await access.AssumeAsync(Lifetime, CancellationToken.None);

            return new CredentialsRefreshState(
                new ImmutableCredentials(assumed.AccessKeyId, assumed.SecretAccessKey, assumed.SessionToken),
                assumed.Expiration?.ToUniversalTime() ?? DateTime.UtcNow.Add(Lifetime));
        }
    }
}
