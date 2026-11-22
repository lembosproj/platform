using System.Reflection;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using StrawberryShake;

namespace Lembos.Platform.Worker.Tests.Workflows;

/// <summary>
/// Stands in for the Orchestrator's client: answers each query with what the test gave it, and writes down every
/// operation it is sent, in order, with its input.
/// </summary>
/// <remarks>
/// An operation the test gave no answer is answered with no data and no errors, which is what a mutation returning only
/// an id comes back as to a caller that reads nothing of it.
/// </remarks>
internal sealed class OrchestratorStandIn
{
    private readonly Dictionary<string, Func<object?>> _answers = [];
    private readonly Dictionary<string, string> _refusals = [];
    private readonly Dictionary<string, int> _lostRaces = [];
    private readonly List<(string Operation, object? Input)> _sent = [];

    public OrchestratorStandIn() =>
        Client = (IOrchestratorInternalClient)StandIn.Of(
            typeof(IOrchestratorInternalClient),
            (method, _) => method.Name.StartsWith("get_", StringComparison.Ordinal)
                ? Operation(method.Name["get_".Length..], method.ReturnType)
                : null);

    public IOrchestratorInternalClient Client { get; }

    /// <summary>
    /// Answers <paramref name="operation"/> — its name on the client — with what <paramref name="data"/> returns then.
    /// </summary>
    public OrchestratorStandIn Answer(string operation, Func<object?> data)
    {
        _answers[operation] = data;
        return this;
    }

    /// <summary>
    /// Refuses every send of <paramref name="operation"/>, as the Orchestrator refuses a move its aggregate does not
    /// allow: an error that carries no exception.
    /// </summary>
    public OrchestratorStandIn Refuse(string operation, string message)
    {
        _refusals[operation] = message;
        return this;
    }

    /// <summary>
    /// Answers the first <paramref name="times"/> sends of <paramref name="operation"/> as the Orchestrator answers a write
    /// that lost a race to another change of the same record; the sends after it land.
    /// </summary>
    public OrchestratorStandIn LoseRace(string operation, int times)
    {
        _lostRaces[operation] = times;
        return this;
    }

    /// <summary>The inputs each send of <paramref name="operation"/> carried, in the order they were sent.</summary>
    public IReadOnlyList<TInput> Sent<TInput>(string operation)
    {
        lock (_sent)
            return [.. _sent.Where(sent => sent.Operation == operation).Select(sent => sent.Input).OfType<TInput>()];
    }

    /// <summary>Every operation sent, by name, in order.</summary>
    public IReadOnlyList<string> Operations
    {
        get
        {
            lock (_sent)
                return [.. _sent.Select(sent => sent.Operation)];
        }
    }

    private object Operation(string name, Type operation) =>
        StandIn.Of(operation, (method, args) =>
        {
            if (method.Name != "ExecuteAsync")
                return null;

            lock (_sent)
                _sent.Add((name, args?.FirstOrDefault(arg => arg is not CancellationToken)));

            var result = method.ReturnType.GetGenericArguments()[0];
            var data = _answers.TryGetValue(name, out var answer) ? answer() : null;
            IReadOnlyList<IClientError> errors = _refusals.TryGetValue(name, out var refusal) ? [new ClientError(refusal)] : [];

            lock (_lostRaces)
            {
                if (_lostRaces.TryGetValue(name, out var left) && left > 0)
                {
                    _lostRaces[name] = left - 1;
                    errors = [new ClientError("The entity was modified by someone else.", code: "PRECONDITION_FAILED")];
                }
            }

            var answered = StandIn.Of(result, (member, _) => member.Name switch
            {
                "get_Data" => data,
                "get_Errors" => errors,
                _ => null
            });

            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, [answered]);
        });

    /// <summary>An interface answered member by member.</summary>
    public class StandIn : DispatchProxy
    {
        private Func<MethodInfo, object?[]?, object?> _answer = null!;

        public static object Of(Type contract, Func<MethodInfo, object?[]?, object?> answer)
        {
            var proxy = Create(contract, typeof(StandIn));
            ((StandIn)proxy)._answer = answer;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => _answer(method!, args);
    }
}
