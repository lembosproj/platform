using Lembos.Core.Organization;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.Drift.Configuration;
using Lembos.Platform.Worker.Workflows.Liveness.Configuration;
using Lembos.Platform.Worker.Workflows.Notifications.Configuration;
using Lembos.Platform.Worker.Workflows.Retention.Configuration;
using Lembos.ServiceDefaults;

namespace Lembos.Platform.Worker.Configuration;

/// <summary>
/// Everything this worker reads from configuration. Composition takes what it needs from here, and nothing reads
/// <c>IConfiguration</c> again.
/// </summary>
/// <remarks>
/// Task queues are not here. They are constants in <c>PlatformWorkflows</c>, because the other end of each queue is in
/// another process and changing one end alone breaks the pair. Client ids, roles and account names are not here
/// either: they are in <c>BuiltInServiceAccounts</c>. Only the secrets are left, because a deployment decides them.
/// </remarks>
internal sealed record WorkerConfiguration(
    ServiceAccountsConfig Identity,
    PlatformServicesConfig Services,
    DirectorySources Directories,
    DirectoryRoleBindingsConfig RoleBindings,
    DirectorySyncScheduleConfig Schedule,
    DeprovisioningGuardConfig Deprovisioning,
    UserManagementConfig UserManagement,
    WorkspaceConfig ProvisioningWorkspace,
    CapacityConfig Capacity,
    LivenessConfig Liveness,
    ToolchainConfig Toolchain,
    TranscriptRetentionConfig Transcripts,
    AuditRetentionConfig Audit,
    DriftSweepConfig Drift,
    NotificationsConfig Notifications,
    MailConfig Mail);

internal static class WorkerConfigurationExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        /// <summary>
        /// Binds and checks every section once, before anything is composed against it. Each section is registered as a
        /// singleton, so classes take what they need through the constructor.
        /// </summary>
        /// <remarks>
        /// <c>required: false</c> marks a section whose defaults work, so a developer who runs this worker alone need
        /// not supply what the app host would send. Those sections are still bound strictly: an unknown key is an
        /// error.
        /// </remarks>
        public WorkerConfiguration AddWorkerConfiguration() =>
            builder.LoadConfiguration(load => new WorkerConfiguration(
                Identity: load.Add<ServiceAccountsConfig>(ServiceAccountsConfig.SectionName)
                    .Resolved(builder.Configuration.ResolveServiceUrl),
                Services: load.Add<PlatformServicesConfig>(PlatformServicesConfig.SectionName),

                // Optional: a worker with no directory configured is a supported state, not a
                // misconfiguration. What is checked is each one turned on — a GitHub App without its key, a
                // GitLab group without a token, an Entra group named rather than given by id.
                Directories: new DirectorySources(
                    load.Add<GitHubDirectoryConfig>(GitHubDirectoryConfig.SectionName, required: false),
                    load.Add<GitLabDirectoryConfig>(GitLabDirectoryConfig.SectionName, required: false),
                    load.Add<EntraDirectoryConfig>(EntraDirectoryConfig.SectionName, required: false),
                    load.Add<OktaDirectoryConfig>(OktaDirectoryConfig.SectionName, required: false),
                    load.Add<DirectoryAttributesConfig>(DirectoryAttributesConfig.SectionName, required: false)),

                // Optional, and empty is meaningful: no bindings means roles stay the platform's own.
                RoleBindings: load.Add<DirectoryRoleBindingsConfig>(
                    DirectoryRoleBindingsConfig.SectionName, required: false),

                Schedule: load.Add<DirectorySyncScheduleConfig>(
                    DirectorySyncScheduleConfig.SectionName, required: false),

                Deprovisioning: load.Add<DeprovisioningGuardConfig>(
                    DeprovisioningGuardConfig.SectionName, required: false),

                UserManagement: load.Add<UserManagementConfig>(
                    UserManagementConfig.SectionName, required: false),

                // Optional: the defaults are a working configuration on a developer's machine, and what a
                // deployment overrides is where the volumes are mounted.
                ProvisioningWorkspace: load.Add<WorkspaceConfig>(
                    WorkspaceConfig.SectionName, required: false),

                // Optional for the same reason: the targets suit a two-gigabyte pod and a laptop alike.
                Capacity: load.Add<CapacityConfig>(CapacityConfig.SectionName, required: false),
                // Optional: the defaults check a group ten minutes after it fell quiet, which suits every deployment.
                Liveness: load.Add<LivenessConfig>(LivenessConfig.SectionName, required: false),
                // Optional: the defaults are the releases the executors are tested with (docs/compatibility.md).
                Toolchain: load.Add<ToolchainConfig>(ToolchainConfig.SectionName, required: false),

                // Optional: absent keeps every transcript, which is the answer that removes nothing.
                Transcripts: load.Add<TranscriptRetentionConfig>(
                    TranscriptRetentionConfig.SectionName, required: false),

                // Optional for the same reason: absent keeps every audit entry.
                Audit: load.Add<AuditRetentionConfig>(AuditRetentionConfig.SectionName, required: false),

                // Optional for the same reason: absent checks nothing on a schedule, which changes nothing.
                Drift: load.Add<DriftSweepConfig>(DriftSweepConfig.SectionName, required: false),

                // Optional: a worker run alone sends no notifications, and one that is asked to says what it lacks.
                Notifications: load.Add<NotificationsConfig>(NotificationsConfig.SectionName, required: false),

                // Optional: who mail comes from has a default, and a relay that asks for no login needs nothing else.
                Mail: load.Add<MailConfig>(MailConfig.SectionName, required: false)));
    }
}
