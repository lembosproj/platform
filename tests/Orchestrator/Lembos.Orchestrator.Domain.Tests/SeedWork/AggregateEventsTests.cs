using System.Reflection;
using System.Reflection.Emit;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

/// <summary>
/// Every change an aggregate takes raises an event.
/// </summary>
/// <remarks>
/// The events are three things at once: the audit trail, the trigger table for cross-service work, and
/// since ADR013 the announcement every page showing the aggregate re-reads on. A public method that writes
/// state and raises nothing is a change nobody is told about, and nothing fails to say so — the page just
/// stays as it was until somebody reloads it.
/// <para>
/// Read off the IL rather than exercised, because exercising every mutator of every aggregate is the
/// whole domain test suite. A method writes state when it stores to one of its own fields or calls one of
/// its own setters; it raises when it, or a method of its own type it calls, calls
/// <see cref="Entity.RaiseDomainEvent"/>. That is a guard, not a proof: a mutator that only appends to a
/// collection is not seen writing, and one that raises on a path it never takes is seen raising.
/// </para>
/// </remarks>
[TestClass]
public class AggregateEventsTests
{
    private static readonly MethodInfo Raise =
        typeof(Entity).GetMethod("RaiseDomainEvent", BindingFlags.NonPublic | BindingFlags.Instance)!;

    // Why: the silent failure this prevents is the one described above, and it is the easiest change in the
    // codebase to make — a new method on an aggregate that forgets the one line every neighbour has.
    [TestMethod]
    public void EveryPublicMutatorOfAnAggregateRoot_RaisesADomainEvent()
    {
        var roots = typeof(Entity).Assembly
            .GetTypes()
            .Where(type => typeof(IAggregateRoot).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false })
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

        Assert.IsNotEmpty(roots, "No aggregate roots were found; this guard has nothing to check.");

        var silent = new List<string>();

        foreach (var root in roots)
        {
            var mutators = root
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName && method.GetMethodBody() is not null)
                .Where(method => Writes(method, root));

            silent.AddRange(mutators
                .Where(method => !Raises(method, root, []))
                .Select(method => $"{root.Name}.{method.Name}"));
        }

        Assert.IsEmpty(
            silent,
            "Public methods that write an aggregate's state and raise no domain event, so no page is told and "
            + $"no audit entry is written: {string.Join(", ", silent)}.");
    }

    /// <summary>Whether the method stores to a field of its aggregate or calls one of the aggregate's own setters.</summary>
    private static bool Writes(MethodInfo method, Type root) =>
        Instructions(method).Any(instruction =>
            (instruction.Op == OpCodes.Stfld && ResolveField(method, instruction.Token) is { } field && Owns(root, field.DeclaringType))
            || (IsCall(instruction.Op) && ResolveMethod(method, instruction.Token) is { } called
                && called.Name.StartsWith("set_", StringComparison.Ordinal) && Owns(root, called.DeclaringType)));

    /// <summary>Whether the method, or a method of its own aggregate it calls, raises an event.</summary>
    private static bool Raises(MethodBase method, Type root, HashSet<MethodBase> visited)
    {
        if (!visited.Add(method))
            return false;

        foreach (var instruction in Instructions(method))
        {
            if (!IsCall(instruction.Op) || ResolveMethod(method, instruction.Token) is not { } called)
                continue;

            if (called.Equals(Raise))
                return true;

            // A private helper that raises counts for the method that calls it; so does a base-class method
            // such as ChangeOwner's hook. Only the aggregate's own type and its bases — a call out to a child
            // entity or a value object raises nothing for this aggregate.
            if (Owns(root, called.DeclaringType) && called.GetMethodBody() is not null && Raises(called, root, visited))
                return true;
        }

        return false;
    }

    private static bool Owns(Type root, Type? declaring) =>
        declaring is not null && declaring.IsAssignableFrom(root) && declaring != typeof(object);

    private static bool IsCall(OpCode op) => op == OpCodes.Call || op == OpCodes.Callvirt;

    private static FieldInfo? ResolveField(MethodBase method, int token)
    {
        try
        {
            return method.Module.ResolveField(token, TypeArguments(method), MethodArguments(method));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static MethodBase? ResolveMethod(MethodBase method, int token)
    {
        try
        {
            return method.Module.ResolveMethod(token, TypeArguments(method), MethodArguments(method));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static Type[]? TypeArguments(MethodBase method) =>
        method.DeclaringType?.IsGenericType is true ? method.DeclaringType.GetGenericArguments() : null;

    private static Type[]? MethodArguments(MethodBase method) =>
        method.IsGenericMethod ? method.GetGenericArguments() : null;

    // ── Reading IL ──

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(op => op.Value);

    /// <summary>The opcodes of a method with the token each carries, where it carries one.</summary>
    private static IEnumerable<(OpCode Op, int Token)> Instructions(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();

        if (il is null)
            yield break;

        var at = 0;

        while (at < il.Length)
        {
            short value = il[at] == 0xFE ? (short)(0xFE00 | il[at + 1]) : il[at];
            at += il[at] == 0xFE ? 2 : 1;

            var op = OpCodesByValue[value];
            var token = 0;

            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    at += 1;
                    break;
                case OperandType.InlineVar:
                    at += 2;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    at += 8;
                    break;
                case OperandType.InlineSwitch:
                    at += 4 + 4 * BitConverter.ToInt32(il, at);
                    break;
                default:
                    token = BitConverter.ToInt32(il, at);
                    at += 4;
                    break;
            }

            yield return (op, token);
        }
    }
}
