using MudBlazor;

namespace Lembos.Components.Services;

public interface IPersistentSnackbar
{
    Task RenderPersistedMessagesAsync();

    ValueTask AddAfterReloadAsync(string message, Severity severity = Severity.Normal);
}
