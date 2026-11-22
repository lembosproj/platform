using DispatchR.Abstractions.Send;
using FluentValidation;
using ValidationException = Lembos.Orchestrator.Application.Exceptions.ValidationException;

namespace Lembos.Orchestrator.Application.Behaviors;

/// <summary>
/// Runs every registered validator for the request before any aggregate is loaded.
/// </summary>
/// <remarks>
/// It comes early in the chain on purpose: only the domain rejection and telemetry behaviors wrap it. Rejecting
/// malformed input costs one dictionary lookup. Letting it through costs a database read, and it produces a domain
/// exception whose message is written for a developer, not for an API caller.
/// </remarks>
public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, ValueTask<TResponse>>
    where TRequest : class, IRequest<TRequest, ValueTask<TResponse>>
{
    public IRequestHandler<TRequest, ValueTask<TResponse>> NextPipeline { get; set; } = null!;

    public async ValueTask<TResponse> Handle(TRequest request, CancellationToken cancellationToken)
    {
        if (validators.TryGetNonEnumeratedCount(out var count) && count == 0)
            return await NextPipeline.Handle(request, cancellationToken);

        var context = new ValidationContext<TRequest>(request);
        var failures = new List<FluentValidation.Results.ValidationFailure>();

        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(context, cancellationToken);
            if (!result.IsValid)
                failures.AddRange(result.Errors);
        }

        if (failures.Count > 0)
        {
            var errors = failures
                .GroupBy(failure => failure.PropertyName)
                .ToDictionary(group => group.Key, group => group.Select(f => f.ErrorMessage).ToArray());
            throw new ValidationException(errors);
        }

        return await NextPipeline.Handle(request, cancellationToken);
    }
}
