using DispatchR.Abstractions.Send;

namespace Lembos.Orchestrator.Application.Common;

/// <summary>
/// Marks a request as a write. The pipeline commits exactly one unit of work per command and none per
/// query, so this is what keeps a read path from ever flushing tracked changes it did not intend to.
/// </summary>
public interface ICommand;

/// <summary>Marks a request as a read. Never commits, never raises domain events.</summary>
public interface IQuery;

/*
 * The two interfaces below are what a request actually declares. They exist to keep the mediator's shape out
 * of the request files: written directly, every command ended in
 *
 *     : IRequest<RenameApiCommand, ValueTask<Guid>>, ICommand
 *
 * which names its own type back to itself, spells out an awaitable the caller never sees, and repeats the
 * write/read marker that the name already carries — three hundred times.
 *
 * These are aliases, not a layer: a request implementing ICommand<TSelf> still *is* an IRequest and still
 * *is* an ICommand, so the pipeline behaviours, the handlers and the schema's operation discovery all keep
 * working on the types they already match against. Nothing downstream knows this changed.
 */

/// <summary>
/// A write that returns <typeparamref name="TResponse"/>.
/// </summary>
/// <typeparam name="TSelf">The declaring type itself, which the mediator uses to resolve the handler.</typeparam>
public interface ICommand<TSelf, TResponse> : IRequest<TSelf, ValueTask<TResponse>>, ICommand
    where TSelf : class, ICommand<TSelf, TResponse>;

/// <summary>
/// A write that returns the affected aggregate's id, as most commands do.
/// </summary>
public interface ICommand<TSelf> : ICommand<TSelf, Guid>
    where TSelf : class, ICommand<TSelf>;

/// <summary>
/// A read that returns <typeparamref name="TResponse"/>. A nullable response means "no such entity" is a valid answer,
/// which the schema shows as a nullable field, not as an error.
/// </summary>
public interface IQuery<TSelf, TResponse> : IRequest<TSelf, ValueTask<TResponse>>, IQuery
    where TSelf : class, IQuery<TSelf, TResponse>;

/// <summary>
/// Marks an edit of the aggregate that <see cref="Id"/> names as one that a caller can make against the concurrency
/// token it read.
/// </summary>
/// <remarks>
/// The token is optional for the caller. The pipeline checks it once, where the aggregate is loaded (see ADR008). A
/// caller that sends no token gets only the concurrency token's own check between load and save. Every activity and
/// every older client relies on that.
/// <para>
/// <see cref="Id"/> is the aggregate root's id, also on a draft edit. A draft is inside its root's boundary and changes
/// the root's token, so the root's token is the one that a caller read.
/// </para>
/// </remarks>
public interface IExpectsConcurrencyToken
{
    Guid Id { get; }

    /// <summary>The <c>audit.concurrencyToken</c> the caller read; null when it expects nothing.</summary>
    long? ExpectedConcurrencyToken { get; }
}

/// <summary>
/// The flat RBAC permission a request requires, in <c>scope:resource:action</c> form.
/// </summary>
/// <remarks>
/// It is declared as a string, not as a typed reference, because an attribute argument must be a compile-time
/// constant. The value is resolved against the closed <c>Permission</c> set at startup, so a typo fails at once instead
/// of silently protecting nothing.
/// <para>
/// The schema also reads it. The type interceptor turns it into the field's <c>@authorize</c> directive, so a
/// permission is written once, here, and never repeated in the GraphQL layer.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RequiresPermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

/// <summary>
/// Marks a command whose subject an external directory owns when the platform is directory-sourced.
/// </summary>
/// <remarks>
/// The mode decides <em>where write authority lives</em>. In directory-sourced mode, neither service has it. An edit
/// accepted here would be committed, kept for up to one sync interval, and then silently overwritten by the
/// directory's value. That is the "the platform keeps undoing my change" failure, moved one layer up, where it is
/// harder to see.
/// <para>
/// The command is refused, not hidden. It is refused on the command, not in each handler, so anyone who reads the
/// command sees the marker, and a handler cannot forget to check it.
/// </para>
/// <para>
/// This is about authority, not about permission. A caller may hold <c>organization:users:manage</c> and still be
/// refused. Nobody may write these fields here, an administrator included, because no value that this service writes
/// would survive.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class DirectoryOwnedAttribute(string field) : Attribute
{
    /// <summary>What the directory owns, named for the refusal message.</summary>
    public string Field { get; } = field;

    /// <summary>
    /// Only refuse when the directory has actually been given this field.
    /// </summary>
    /// <remarks>
    /// This is for roles. They are the one directory-owned field that a platform can decline to hand over. Taking
    /// people from a directory while still deciding yourself what each of them may do is a normal setup, and it is
    /// the default. Marking those commands without this condition would leave such an installation unable to assign
    /// a role at all. The command would be refused here, and nothing would grant the role, because nothing was bound.
    /// </remarks>
    public bool OnlyWhenRolesAreBound { get; init; }
}
