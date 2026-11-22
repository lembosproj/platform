using Lembos.Core.Activity;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Shared.Notifications;

/// <summary>
/// The signed-in person's unread count, kept up to date for as long as their circuit lives (ADR019). The bell shows it,
/// and the notifications page reads its data again when it changes.
/// </summary>
/// <remarks>
/// There is one per circuit, started by the first component that shows it, because the bar draws the bell twice (phone
/// and desktop). It follows every inbox through the pod's hub. That is one stream, held by the Portal's watcher for
/// everybody on the pod, rather than one stream per signed-in person. It reacts only to its own person's id, and reads
/// the count again as that person. When the stream comes back after a drop, it reads the count again too, because
/// nobody was told about what changed in the meantime.
/// </remarks>
public sealed class InboxFeed(
    IOrchestratorClient orchestrator,
    IEntityActivityHub hub,
    AuthenticationStateProvider authentication,
    ILogger<InboxFeed> logger) : IActivityListener, IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private bool _started;
    private Guid? _person;
    private IDisposable? _following;

    /// <summary>
    /// The context it was started in, inside the person's circuit. Announcements arrive on the hub's loop, which
    /// belongs to no circuit, and a read made from there would find no session to send.
    /// </summary>
    private ExecutionContext? _circuit;

    /// <summary>How many notifications the person has not read. Null until the first answer.</summary>
    public int? Unread { get; private set; }

    /// <summary>
    /// Raised when the inbox changes: the count, or anything that a page showing the inbox would read again.
    /// </summary>
    public event Func<Task>? Changed;

    /// <summary>Reads the count and starts following, once; later calls do nothing.</summary>
    public async Task EnsureStartedAsync()
    {
        if (_started)
            return;

        _started = true;
        _person = (await authentication.GetAuthenticationStateAsync()).User.PrincipalId;
        _circuit = ExecutionContext.Capture();

        // Nobody to answer to: an announcement names a person, and a principal without an id is none of them.
        if (_person is not null)
            _following = hub.Follow(ActivityKey.Type(InboxActivity.Type), this);

        await RefreshAsync();
    }

    /// <summary>
    /// Takes a count a mutation already answered with, so the bell moves without waiting for the stream.
    /// </summary>
    public async Task SetAsync(int unread)
    {
        Unread = unread;
        await RaiseAsync();
    }

    public async Task RefreshAsync()
    {
        try
        {
            var result = await orchestrator.GetUnreadNotificationCount.ExecuteAsync(_stop.Token);

            if (result.Data is { } data)
                Unread = data.UnreadNotificationCount;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // A bell that could not ask keeps the number it had: it is a hint, and the page is the answer.
            logger.LogDebug(failure, "Could not read the unread notification count.");
        }

        await RaiseAsync();
    }

    void IActivityListener.OnActivity(EntityActivity activity)
    {
        if (activity.Id == _person)
            Dispatch();
    }

    void IActivityListener.OnResync() => Dispatch();

    private void Dispatch()
    {
        if (_stop.IsCancellationRequested)
            return;

        if (_circuit is null)
            _ = RefreshAsync();
        else
            ExecutionContext.Run(_circuit, _ => _ = RefreshAsync(), null);
    }

    private async Task RaiseAsync()
    {
        if (Changed is { } changed)
        {
            foreach (var handler in changed.GetInvocationList().Cast<Func<Task>>())
                await handler();
        }
    }

    public void Dispose()
    {
        _following?.Dispose();
        _stop.Cancel();
        _stop.Dispose();
    }
}
