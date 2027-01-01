using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using FluentValidation;
using Lembos.Orchestrator.Application.Behaviors;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Validation;
using ValidationException = Lembos.Orchestrator.Application.Exceptions.ValidationException;

namespace Lembos.Orchestrator.Application.Tests.Validation;

/// <summary>Every request validator can be built, and each of its rules names the property it is about.</summary>
[TestClass]
public sealed class EveryValidatorTests
{
    // Why: a validator is built when its request arrives, so one that cannot be built fails every such request with
    // "Unexpected error.", and no handler test sees it, because those construct the handler directly. Publishing a spec
    // version failed that way: a shared rule read the property's name off a delegate, which has none.
    [TestMethod]
    public void EveryValidator_IsBuilt_AndNamesThePropertyOfEachRule()
    {
        // Given
        var validators = typeof(CommonRules).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, ContainsGenericParameters: false } && type.IsAssignableTo(typeof(IValidator)))
            .ToList();

        // When
        var broken = validators.SelectMany(ProblemsOf).ToList();

        // Then
        Assert.IsGreaterThan(100, validators.Count, "The validators were not found, so nothing was checked.");
        Assert.IsEmpty(broken, string.Join(Environment.NewLine, broken));
    }

    // Why: refusals are grouped by property, and a rule about the whole request has none. Without a key to group it under,
    // the refusal would itself fail, and the caller would be told "Unexpected error." instead of what to correct.
    [TestMethod]
    public async Task ARuleAboutTheWholeRequest_IsRefusedUnderTheNameItWasGiven()
    {
        // Given
        var command = new PublishApiSpecVersionCommand(Guid.CreateVersion7(), "1.0.0");
        var behavior = new ValidationBehavior<PublishApiSpecVersionCommand, Guid>([new PublishApiSpecVersionCommandValidator()]);

        // When
        var refusal = await Assert.ThrowsExactlyAsync<ValidationException>(
            async () => await behavior.Handle(command, CancellationToken.None));

        // Then
        Assert.AreEqual("Content", refusal.Errors.Keys.Single());
    }

    private static IEnumerable<string> ProblemsOf(Type type)
    {
        object validator;

        try
        {
            validator = Activator.CreateInstance(type, nonPublic: true)!;
        }
        catch (TargetInvocationException failure)
        {
            return [$"{type.Name} cannot be built: {failure.InnerException!.Message}"];
        }

        return ((IEnumerable)validator).Cast<IValidationRule>()
            // A rule about the whole request has no property to name. The test below covers how it is refused.
            .Where(rule => string.IsNullOrEmpty(rule.PropertyName) && rule.Expression?.Body is not ParameterExpression)
            .Select(rule => $"{type.Name} has a rule that names no property: {rule.Expression}");
    }
}
