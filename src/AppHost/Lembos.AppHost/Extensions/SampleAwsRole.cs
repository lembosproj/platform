using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;

namespace Lembos.AppHost.Extensions;

/// <summary>
/// The role the sample's AWS accounts are reached as, made in the AWS emulator each time it becomes ready.
/// </summary>
/// <remarks>
/// <b>Not the emulator's own key.</b> Floci 2.x refuses a cluster token signed with its deployer key, because that
/// key's secret is public and anyone could sign one. EKS on AWS refuses a key it does not know for the same reason. A
/// role assumed from that key gets a secret of its own, which only Floci and the platform hold. So the platform signs
/// in to the accounts, and through them to their clusters, as the role.
/// <para>
/// Made when the emulator is ready, before anything waiting for it starts, and again on every start: Floci keeps its
/// state in memory, so a role made by an earlier run is gone.
/// </para>
/// </remarks>
internal static class SampleAwsRole
{
    public const string Name = "lembos-sample";

    /// <summary>In the emulator's one account, which every seeded account target names.</summary>
    public const string Arn = "arn:aws:iam::000000000000:role/" + Name;

    /// <summary>The deployer key the emulator seeds, which the role is assumed from.</summary>
    private const string DeployerKey = "floci";

    /// <summary>The longest session AWS allows, so no lifetime the platform asks for is refused.</summary>
    private const int MaxSessionSeconds = 43200;

    private const string TrustsTheAccount = """
        {"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::000000000000:root"},"Action":"sts:AssumeRole"}]}
        """;

    private const string AdministratorAccess = "arn:aws:iam::aws:policy/AdministratorAccess";

    extension(IResourceBuilder<FlociAwsContainerResource> floci)
    {
        public IResourceBuilder<FlociAwsContainerResource> WithSampleRole() =>
            floci.OnResourceReady(async (resource, _, ct) => await EnsureAsync(resource.GetEndpoint("aws").Url, ct));
    }

    private static async Task EnsureAsync(string endpoint, CancellationToken ct)
    {
        using var iam = new AmazonIdentityManagementServiceClient(
            new BasicAWSCredentials(DeployerKey, DeployerKey),
            new AmazonIdentityManagementServiceConfig { ServiceURL = endpoint });

        try
        {
            await iam.CreateRoleAsync(new CreateRoleRequest
            {
                RoleName = Name,
                Description = "What the Lembos sample's AWS accounts are reached as.",
                MaxSessionDuration = MaxSessionSeconds,
                AssumeRolePolicyDocument = TrustsTheAccount
            }, ct);
        }
        catch (EntityAlreadyExistsException)
        {
            // The emulator was kept from a run that made it; its policy is attached again below either way.
        }

        await iam.AttachRolePolicyAsync(new AttachRolePolicyRequest { RoleName = Name, PolicyArn = AdministratorAccess }, ct);
    }
}
