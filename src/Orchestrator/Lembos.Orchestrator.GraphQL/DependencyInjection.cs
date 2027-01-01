using System.Reflection;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.Diagnostics;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types.Descriptors;
using Lembos.Core.Http;
using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Announcements;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Lembos.Orchestrator.GraphQL;

/// <summary>
/// Composition for the schema. A host calls this and maps the endpoint. Everything else is discovered.
/// </summary>
public static class DependencyInjection
{
    public static Assembly SchemaAssembly => typeof(DependencyInjection).Assembly;

    /// <summary>The activity source the schema's own spans are written to.</summary>
    /// <remarks>
    /// The host passes it to <c>AddServiceDefaults</c> (ADR009). The name belongs to the instrumentation package, not
    /// to the namespace the spans come from. A wrong name records nothing and fails no call, so
    /// <c>SchemaTelemetryTests</c> checks that a span arrives.
    /// </remarks>
    public const string ActivitySourceName = "HotChocolate.Diagnostics";

    /// <param name="hostErrorMappings">
    /// Exceptions the schema layer cannot name for itself: in practice EF Core's concurrency failure. The host gives
    /// <c>AddLembosProblemDetails</c> the same shape, for the same reason.
    /// </param>
    public static IRequestExecutorBuilder AddOrchestratorGraphQL(
        this IHostApplicationBuilder builder,
        Func<Exception, ErrorMapping?>? hostErrorMappings = null)
    {
        // In both containers, deliberately. AddErrorFilter<T> registers the filter with the application
        // services as well as the schema's, and the host builds with ValidateOnBuild — so a registration
        // only in the schema container fails startup rather than at first error.
        builder.Services.TryAddSingleton(new HostErrorMappings(hostErrorMappings));

        // The Application layer's outbound edge for a running transcript, wired to Hot Chocolate's topic
        // sender. Registered here because this is the composition that has one — a host that adds the
        // Application layer without the schema is free to register something else, and the worker's calls
        // stay harmless rather than failing on a missing service.
        // Replace, not TryAdd: the Application layer registers a channel that drops what it is given so it
        // composes on its own, and this host is the one that actually has somewhere to send it.
        builder.Services.Replace(
            ServiceDescriptor.Singleton<IExecutionLogChannel, TopicExecutionLogChannel>());

        builder.Services.Replace(
            ServiceDescriptor.Singleton<
                IEntityActivityChannel, TopicEntityActivityChannel>());

        // Each caller's windows (see RateLimitConfig). The host binds its own section first; one that binds none —
        // a test, the schema export — gets the defaults rather than a pipeline that cannot resolve its limiter.
        builder.Services.TryAddSingleton(new RateLimitConfig());
        builder.Services.TryAddSingleton<PrincipalRateLimits>();

        // ── Two schemas from one assembly (ADR009) ──
        //
        // The internal one is all of it, and the only one with subscriptions: served to the platform's own
        // machines, and changed whenever they change. The public one is the contract a person's tools and the
        // community build against: what is internal, and every subscription, is left out (PublicSurface).
        Configure(builder.AddGraphQL(PublicSurface.InternalSchema), hostErrorMappings)
            // The root the subscription classes extend. Theirs is an extension rather than [SubscriptionType],
            // which would add the root to every schema built from this assembly — the public one included, where
            // a root left with no fields is a schema that does not build.
            .AddSubscriptionType()

            // The subscription transport, over the Redis the Portal and Identity already share. Not the
            // in-memory provider: with that one a topic reaches only the subscribers attached to the
            // instance that published it, so the second replica of this API turns every subscription into
            // one that stays open and never yields — a failure with no error anywhere to find it by.
            //
            // The multiplexer is resolved from the host's container rather than the schema's, which is
            // seeded separately. `builder.AddRedisClient` is what puts it there.
            .AddRedisSubscriptions(provider => provider.GetRequiredService<IConnectionMultiplexer>());

        // The contract: the public schema without the Portal's fields, exported to contracts/ and never served, so it is
        // built only when the export asks for it.
        Configure(builder.AddGraphQL(PublicSurface.ContractSchema), hostErrorMappings)
            .TryAddTypeInterceptor<PublicSurface.Interceptor>()
            .TryAddTypeInterceptor<PublicSurface.ContractInterceptor>()
            .ModifyOptions(options =>
            {
                options.RemoveUnreachableTypes = true;
                options.LazyInitialization = true;
            });

        return Configure(builder.AddGraphQL(), hostErrorMappings)
            .TryAddTypeInterceptor<PublicSurface.Interceptor>()
            // What only an internal field used goes with it, so the public contract names no type it cannot reach.
            .ModifyOptions(options => options.RemoveUnreachableTypes = true);
    }

    /// <summary>
    /// What both schemas are built with: the types, and how a request is authorized, priced and answered.
    /// </summary>
    private static IRequestExecutorBuilder Configure(
        IRequestExecutorBuilder graphql,
        Func<Exception, ErrorMapping?>? hostErrorMappings) =>
        graphql
            // Generated. The source generator writes one registration per [QueryType], [MutationType],
            // [ObjectType<T>] and DataLoader in this assembly, so there is no per-module Add* that could
            // fall out of step with the folders. The folder tree is the modularity; the @tag is how a
            // Module reaches the schema. The generated file is emitted to obj/generated so that a type
            // missing its attribute shows up as an absent registration rather than a silent gap.
            .AddGraphQLTypes()
            // Hot Chocolate finds a union member only through a field that returns that type. No field returns these
            // error types, so they are added here.
            .AddType<ValidationError>()
            .AddType<RuleViolationError>()
            .AddType<NotFoundError>()
            .AddType<ConcurrencyError>()
            .TryAddTypeInterceptor<SchemaDescriptions.Interceptor>()

            // Every root field carries a permission policy taken from its contract, so the policy provider
            // has to be present or the schema fails to build rather than failing open. The host registers
            // it unconditionally for exactly that reason.
            .AddAuthorization()

            // Deliberately NOT AddMutationConventions. The convention wraps a mutation's arguments into a
            // generated input type unconditionally, and every resolver here already takes exactly one input
            // object — the command. The result was createApi(input: { input: { ... } }). The payloads it would
            // make are written beside the mutations instead (see ADR009).

            // One span per operation, including the ones refused before a resolver runs. ADR008 puts
            // telemetry outermost because "the outcome most worth recording is a refusal", and the pipeline's
            // TelemetryBehavior cannot see one: a field refused by @authorize never dispatches, so nothing
            // below this would record it.
            //
            // Request scope only. Field-level spans and DataLoader keys are both off — the first is a span
            // per resolver on every query, and the second puts entity ids in traces to no end.
            .AddInstrumentation(options =>
            {
                options.Scopes = ActivityScopes.ExecuteRequest;
                options.EnableResolveFieldValue = false;
                options.IncludeDataLoaderKeys = false;
            })

            .AddConvention<INamingConventions, OrchestratorNaming>()
            // Hot Chocolate resolves schema-scoped services from a container of its own, seeded separately
            // from the host's. The error filter logs there, so it is given the host's logger factory: with a
            // factory of that container's own, which has no provider, an unexpected error is written nowhere.
            .ConfigureSchemaServices((host, services) =>
            {
                services.AddSingleton(host.GetRequiredService<ILoggerFactory>());
                services.AddLogging();
                services.TryAddSingleton(new HostErrorMappings(hostErrorMappings));
            })
            .AddErrorFilter<OrchestratorErrorFilter>()

            // ── Per caller ──
            //
            // The cost limits below price one request; this prices a caller, over a window. After the operation is
            // resolved, so the charge can be the cost the analysis computed and the window the operation's own.
            .AddHttpRequestInterceptor((http, _, request, _) =>
            {
                if (http.Request.Headers.ContainsKey(ApiConsole.Header))
                    request.SetGlobalState(RateLimitRequestMiddleware.FromConsole, true);
                return ValueTask.CompletedTask;
            })
            .UseRequest(
                RateLimitRequestMiddleware.Create,
                key: RateLimitRequestMiddleware.Key,
                after: WellKnownRequestMiddleware.OperationCompilerMiddleware)

            // The default formatter with one change: a spent window answers 429 and Retry-After where the transport
            // lets a client read the body anyway. See OrchestratorResponseFormatter.
            .AddHttpResponseFormatter(services => new OrchestratorResponseFormatter(
                new HttpResponseFormatterOptions(),
                services.GetRequiredService<ITimeProvider>()))

            // ── Cost limits ──
            //
            // Stated rather than inherited. Hot Chocolate defaults both budgets to 1,000 and charges 10 for
            // every async resolver, and each root list declares @listSize(assumedSize: 50) — so a list field
            // is priced at 50 rows whatever `take` a caller passes, because the budget is computed before
            // variables are coerced. That makes one related field per row cost 500, and the default budget
            // affords a catalogue list exactly one relation: `components { items { owner { name } } }` fits
            // and adding the software system it belongs to does not.
            //
            // The symptom is worth naming, because it does not look like a limit. The request is refused
            // during validation, so the caller gets "the maximum allowed field cost was exceeded" with no
            // indication of which field was expensive or what the budget was — and the screen that triggered
            // it is a screen that worked yesterday and gained a column today.
            //
            // 5,000 buys about nine related fields on a page-sized list, which is the shape these screens
            // actually have, while still refusing what the limit is for: nesting lists inside lists, where
            // two levels at the assumed size cost 25,000 before a third is written.
            .ModifyCostOptions(options =>
            {
                options.MaxFieldCost = OperationCost.Maximum;
                options.MaxTypeCost = OperationCost.Maximum;
            })

            // ── Paging ──
            //
            // Stated rather than inherited, as the cost limits are. Hot Chocolate pages 10 rows when a caller names no
            // size; a list here pages 25. 50 is the most a page holds, which the cost analysis prices every list at. Relative cursors fill a connection's forwardCursors and
            // backwardCursors, the nearby pages with their numbers, so a pager can offer page 4 from page 2 (ADR009).
            .ModifyPagingOptions(options =>
            {
                options.DefaultPageSize = Paging.DefaultPageSize;
                options.MaxPageSize = KeysetPages.MaxPageSize;
                options.EnableRelativeCursors = true;
            })

            // ── Depth ──
            //
            // The cost budget above prices breadth — a list inside a list — and says nothing about a query
            // that goes straight down: the catalogue has cycles (a group's parent is a group, a component's
            // system has components), and a query walking one is cheap per level and unbounded in levels. The
            // Portal's deepest operation, fragments expanded, is under ten; sixteen leaves room for a screen to
            // grow and refuses the shape nothing legitimate has.
            //
            // Introspection is left out of the count and left on. It is reachable by authenticated callers
            // only, and the schema is a committed artifact anyway — hiding it from a caller who can read the
            // repository would buy nothing and cost every client's tooling.
            .AddMaxExecutionDepthRule(16, skipIntrospectionFields: true)

            .ModifyOptions(options =>
            {
                // A field with no description is a field a client has to guess at, and the XML comments on
                // the contracts are already the best description available.
                options.SortFieldsByName = true;
            });
}
