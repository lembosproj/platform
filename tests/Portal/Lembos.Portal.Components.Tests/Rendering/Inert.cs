using System.Reflection;
using StrawberryShake;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// An implementation of any interface that does nothing and answers every query with an empty result.
/// </summary>
/// <remarks>
/// Generated rather than written, because <c>IOrchestratorClient</c> has an operation per page — a hand-written
/// fake would be the largest file in the test project and would need editing for every operation added. What a
/// page asks for comes back as a successful result whose data names nothing, which is exactly the not-found
/// case every detail page has to render.
/// <para>
/// Three roles, because the client is three layers deep: the client and its operations hand out more of
/// themselves, an <see cref="IOperationResult{T}"/> succeeds with data, and the data itself answers null to
/// every field.
/// </para>
/// </remarks>
public class Inert : DispatchProxy
{
    private enum Role { Service, Result, Data }

    private Role _role;
    private Type? _dataType;
    private Action<object>? _sent;
    private Func<Type, object?>? _answer;
    private Func<Type, string?>? _refusal;

    /// <param name="sent">Told the argument of every operation executed off this, for a test about what was sent.</param>
    /// <param name="answer">
    /// The data an operation's result carries, by its data type, where a test needs one to say something; null for the
    /// inert answer.
    /// </param>
    /// <param name="refusal">
    /// The server's refusal of an operation, by its result's data type, for a test about what a page shows when one is
    /// refused; null where it succeeds.
    /// </param>
    public static T Of<T>(
        Action<object>? sent = null, Func<Type, object?>? answer = null, Func<Type, string?>? refusal = null) where T : class =>
        (T)Create(typeof(T), Role.Service, dataType: null, sent, answer, refusal);

    private static object Create(
        Type interfaceType,
        Role role,
        Type? dataType,
        Action<object>? sent = null,
        Func<Type, object?>? answer = null,
        Func<Type, string?>? refusal = null)
    {
        var proxy = (Inert)Create(interfaceType, typeof(Inert));
        proxy._role = role;
        proxy._dataType = dataType;
        proxy._sent = sent;
        proxy._answer = answer;
        proxy._refusal = refusal;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);

        if (_role == Role.Service && targetMethod.Name == "ExecuteAsync" && args is [{ } input, ..])
            _sent?.Invoke(input);

        return _role switch
        {
            Role.Result => ResultMember(targetMethod),
            Role.Data => DefaultOf(targetMethod.ReturnType),
            _ => Answer(targetMethod.ReturnType)
        };
    }

    private object? ResultMember(MethodInfo method) => (method.Name, _refusal?.Invoke(_dataType!)) switch
    {
        // A refused command answers no data, and the error the server wrote.
        ("get_Data", { }) => null,
        ("get_Errors", { } refused) => new IClientError[] { new ClientError(refused, "CONFLICT") },
        ("get_Data", null) => _answer?.Invoke(_dataType!) ?? Create(_dataType!, Role.Data, dataType: null),
        ("get_Errors", null) => Array.Empty<IClientError>(),
        _ => DefaultOf(method.ReturnType)
    };

    private object? Answer(Type type)
    {
        if (type == typeof(void))
            return null;
        if (type == typeof(Task))
            return Task.CompletedTask;
        if (type == typeof(ValueTask))
            return ValueTask.CompletedTask;

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var argument = type.GetGenericArguments()[0];

            if (definition == typeof(Task<>))
                return FromResult.MakeGenericMethod(argument).Invoke(null, [Answer(argument)]);
            if (definition == typeof(IOperationResult<>))
                return Create(type, Role.Result, argument, _sent, _answer, _refusal);
            if (definition == typeof(IAsyncEnumerable<>))
                return Nothing.MakeGenericMethod(argument).Invoke(null, []);
        }

        // Any other interface is more of the same — an operation off the client, or a collection, which as a
        // proxy enumerates nothing and counts zero.
        return type.IsInterface ? Create(type, Role.Service, null, _sent, _answer, _refusal) : DefaultOf(type);
    }

    private static object? DefaultOf(Type type) =>
        type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;

    private static readonly MethodInfo FromResult = typeof(Task).GetMethod(nameof(Task.FromResult))!;

    private static readonly MethodInfo Nothing =
        typeof(Inert).GetMethod(nameof(EmptyStream), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static async IAsyncEnumerable<T> EmptyStream<T>()
    {
        await Task.CompletedTask;
        yield break;
    }
}
