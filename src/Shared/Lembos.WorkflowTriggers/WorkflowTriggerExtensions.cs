using Lembos.ServiceDefaults.Temporal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.WorkflowTriggers;

/// <summary>
/// Sets up workflow triggers in a host. It needs one call and a context that holds the trigger table.
/// </summary>
public static class WorkflowTriggerExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        /// <summary>
        /// Registers the trigger writer and, unless disabled, the dispatcher.
        /// </summary>
        /// <remarks>
        /// The Temporal client is registered here rather than left to the caller, because in a host that writes
        /// triggers but cannot start them, the table only grows. A second <c>AddTemporalClient</c> from the caller
        /// is harmless.
        /// </remarks>
        /// <typeparam name="TContext">
        /// The context holding the table; see <see cref="IWorkflowTriggerContext"/>.
        /// </typeparam>
        public IHostApplicationBuilder AddWorkflowTriggers<TContext>()
            where TContext : DbContext, IWorkflowTriggerContext
        {
            var options = new WorkflowTriggerOptions();
            builder.Configuration.GetSection(WorkflowTriggerOptions.SectionName).Bind(options);
            if (options.Validate().ToList() is { Count: > 0 } failures)
            {
                throw new InvalidOperationException(
                    $"The '{WorkflowTriggerOptions.SectionName}' configuration is not valid:"
                    + Environment.NewLine
                    + string.Join(Environment.NewLine, failures.Select(failure => $"  - {failure}")));
            }

            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton<IWorkflowTriggerBackoff>(
                new ExponentialWorkflowTriggerBackoff(options.InitialRetryDelay, options.MaximumRetryDelay));
            builder.Services.AddSingleton<WorkflowTriggerTelemetry>();
            builder.Services.TryAddSingletonTimeProvider();

            // Scoped, both of them: they wrap the caller's DbContext, and the whole guarantee is that a
            // trigger commits with the change that owes it. A singleton writer would hold a context nobody
            // else is saving.
            builder.Services.AddScoped<IWorkflowTriggerWriter, WorkflowTriggerWriter<TContext>>();
            builder.Services.AddScoped<IWorkflowTriggerStore, EfWorkflowTriggerStore<TContext>>();

            builder.AddTemporalClient();
            builder.Services.AddSingleton<IWorkflowStarter, TemporalWorkflowStarter>();

            builder.Services.AddOpenTelemetry()
                .WithMetrics(metrics => metrics.AddMeter(WorkflowTriggerTelemetry.MeterName))
                .WithTracing(tracing => tracing.AddSource(WorkflowTriggerTelemetry.MeterName));

            if (options.Enabled)
                builder.Services.AddHostedService<WorkflowTriggerDispatcher>();

            return builder;
        }
    }

    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers the system clock, unless the host already registered a clock. A test that controls time
        /// registers its own, and this must not overwrite it.
        /// </summary>
        private void TryAddSingletonTimeProvider()
        {
            if (services.All(descriptor => descriptor.ServiceType != typeof(TimeProvider)))
                services.AddSingleton(TimeProvider.System);
        }
    }
}
