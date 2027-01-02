using System.Reflection;
using DispatchR.Extensions;
using FluentValidation;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Behaviors;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.WorkflowTriggers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lembos.Orchestrator.Application;

/// <summary>
/// Composition for the Application layer: the mediator, its pipeline, and the validators.
/// </summary>
/// <remarks>
/// The pipeline order is the decision here, not a detail. Domain rejection is outermost, so that its translation covers
/// the whole pipeline. Telemetry comes next, so that a refused request is still recorded somewhere, because it raises
/// no domain event and opens no unit of work. Validation comes next, so that malformed input costs no database read.
/// Permission comes next, so that an unauthorized caller never reaches a handler. The user management mode check comes
/// after permission. The unit of work wraps only work that was allowed to happen. The expected concurrency token check
/// is innermost, so that an edit it refuses commits nothing.
/// </remarks>
public static class DependencyInjection
{
    public static Assembly ApplicationAssembly => typeof(DependencyInjection).Assembly;

    public static IServiceCollection AddOrchestratorApplication(this IServiceCollection services)
    {
        // A command with no [RequiresPermission] would be reachable by any authenticated caller, and a
        // misspelled one gates nothing while looking configured. Both fail here rather than in production.
        PermissionRegistry.EnsureValid(ApplicationAssembly);

        services.AddValidatorsFromAssembly(ApplicationAssembly, includeInternalTypes: true);

        // TryAdd, not Add: a host that binds the mode from its own configuration registers it before calling
        // this and keeps that value. What this guarantees is that the layer composes on its own — the
        // behavior is registered for every command either way, and a container missing the options would
        // fail at the first dispatch rather than at startup.
        //
        // The fallback is SelfManaged, which is the mode that refuses nothing. Defaulting to
        // DirectorySourced would make an unconfigured host reject invitations it has no directory to
        // replace them with.
        services.TryAddSingleton(new UserManagementConfig());

        // The order is declared, not inferred. Registration sequence does not decide it — DispatchR
        // discovers behaviors from the assembly and chains them by PipelineOrder — so stating it here is the
        // only thing that makes the order above true rather than aspirational.
        services.AddDispatchR(options =>
        {
            options.Assemblies.Add(ApplicationAssembly);
            options.PipelineOrder =
            [
                // Outermost: a domain rejection leaves the layer as the Application's own exception, and
                // everything inside still sees the domain's.
                typeof(DomainRejectionBehavior<,>),
                typeof(TelemetryBehavior<,>),
                typeof(ValidationBehavior<,>),
                typeof(PermissionBehavior<,>),
                // After permission, so a caller who lacks the permission is told that rather than told how
                // this deployment sources its users.
                typeof(UserManagementModeBehavior<,>),
                typeof(UnitOfWorkBehavior<,>),
                // Inside the unit of work, so an edit that compared nothing is refused before it commits.
                typeof(ExpectedConcurrencyTokenBehavior<,>)
            ];
        });

        services.AddScoped<IOwnershipGuard, OwnershipGuard>();

        // The three places a workflow's subject can live, together, because reaching a workflow means reaching its
        // subject and the workflow's own type says which one that is.
        services.AddScoped<SubjectRepositories>();

        // Whether what a webhook is narrowed to is its group's to pick, asked of the aggregates it names (ADR020).
        services.AddScoped<WebhookNarrowingCheck>();

        // Decisions the Orchestrator takes itself when something it owns finishes: dispatched from the trigger
        // table like a workflow start, run here as the platform (see ActingAsPlatform).
        services.AddScoped<ActingAsPlatform>();
        services.AddScoped<ILocalTriggerHandler, ProvisionEnvironmentVersionTrigger>();
        services.AddScoped<ILocalTriggerHandler, ProvisionQueueTrigger>();
        services.AddScoped<ILocalTriggerHandler, ResourceReleaseTrigger>();
        services.AddScoped<ILocalTriggerHandler, ReleaseDestinationsTrigger>();
        services.AddScoped<ILocalTriggerHandler, StartConnectionCheckTrigger>();
        services.AddScoped<ILocalTriggerHandler, StartInspectTrigger>();
        services.AddScoped<ILocalTriggerHandler, StartDocumentationReadTrigger>();
        services.AddScoped<ILocalTriggerHandler, WorkflowProgressTrigger>();
        services.AddScoped<ILocalTriggerHandler, PassGraceTrigger>();
        services.AddScoped<ILocalTriggerHandler, SlotEmptiedTrigger>();
        services.AddScoped<ILocalTriggerHandler, PassEmptyTrigger>();
        services.AddScoped<ILocalTriggerHandler, DrainOverdueTrigger>();
        services.AddScoped<ILocalTriggerHandler, NotifyTrigger>();
        services.AddScoped<ILocalTriggerHandler, PublishWebhookEventsTrigger>();

        // Where a running provisioning's transcript goes. This one drops it, which is the right answer for
        // any host that composes no subscription transport — the worker publishes whether or not anybody
        // could be watching, and a missing registration would turn that into a failed apply. The host that
        // serves the schema replaces it. See ExecutionLogChunk.
        services.TryAddSingleton<
            IExecutionLogChannel,
            DiscardedExecutionLogChannel>();

        // Keeping every transcript and every audit entry, which is the answer that deletes nothing for a host that
        // says nothing about retention. The host that reads the platform's settings replaces both.
        services.TryAddSingleton(TranscriptRetention.KeepForever);
        services.TryAddSingleton(AuditRetention.KeepForever);

        // No scheduled drift checks, for a host that says nothing about them; the host that reads the platform's
        // settings replaces it.
        services.TryAddSingleton(DriftCheckInterval.Off);

        // How much of a folder a documentation read takes, at their defaults, for a host that says nothing about
        // them; the host that reads the platform's settings replaces them.
        services.TryAddSingleton(DocumentationLimits.Default);
        services.TryAddSingleton(DocumentationSearchLanguage.Default);
        services.AddScoped<DocumentationSubjects>();

        // No Portal origin, for a host that says nothing about one: an event a webhook is owed then fails saying so.
        // The host that reads its configuration replaces it.
        services.TryAddSingleton(WebhookSourceConfiguration.Unset);

        // What tells a watching page that something moved. Same argument again: a host without a transport
        // drops it rather than failing the command that raised it.
        services.TryAddSingleton<
            IEntityActivityChannel,
            DiscardedEntityActivityChannel>();

        // Scoped because the instance is the per-request memo: reach cannot change inside a request, and a
        // handler that guards three entities must not pay for three identical queries.
        services.AddScoped<ICurrentPrincipalReach, CurrentPrincipalReach>();
        services.AddScoped<IPolicyEvaluator, PolicyEvaluator>();

        // Judges the work at every instance at planning, whatever it realises — the request-time subjects below cover
        // only component rollouts.
        services.AddScoped<InstancePolicyCheck>();
        services.AddScoped<PromotionPolicyCheck>();
        services.AddScoped<ReleaseHoldCheck>();
        services.AddScoped<TeardownRequestCheck>();
        services.AddScoped<EnvironmentBuildCheck>();
        services.AddScoped<ApproverCheck>();
        services.AddScoped<RedeployCheck>();
        services.AddScoped<NextStepReader>();
        services.AddScoped<WorkflowDetailReader>();
        services.AddScoped<ActivitySubjectResolver>();
        services.AddScoped<DependencyBuildCheck>();
        services.AddScoped<ReleaseReader>();

        // What an instance's module is called with. The Worker asks for it rather than resolving the vocabulary
        // itself, and planning records it.
        services.AddScoped<InstanceInputResolver>();
        services.AddScoped<CheckStepResolver>();
        services.AddScoped<CheckedSubjectResolver>();
        services.AddScoped<WorkflowStepMoves>();
        services.AddScoped<StepTranscriptRecorder>();
        services.AddScoped<InstanceWorkflowStarter>();
        services.AddScoped<DriftCheckHistory>();
        services.AddScoped<AuditedWorkflows>();
        services.AddScoped<StateAccessChecks>();

        // Answers the questions an InstanceSpec cannot ask from inside itself: what the blueprint
        // says this side owns, what a dependency's blueprint publishes, and whether publishing
        // would close a loop.
        services.AddScoped<
            IInstanceSpecInputValidator,
            InstanceSpecInputValidator>();

        // Spec versions as documents (ADR005): names resolved through the repositories.

        // No request is judged by policy in the pipeline: work at an instance asks InstancePolicyCheck at its gate and
        // its policy steps, however the work was asked for.

        return services;
    }
}
