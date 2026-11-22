using Blazored.LocalStorage;
using MudBlazor;

namespace Lembos.Components.Services;

public class PersistentSnackbarService(ISnackbar snackbar, ILocalStorageService localStorage) : IPersistentSnackbar
{
    private class SnackbarMessage
    {
        public required string Message { get; init; }
        public Severity Severity { get; init; }
    }

    private const string Key = "snackbar-messages";

    public async Task RenderPersistedMessagesAsync()
    {
        var items = await localStorage.GetItemAsync<List<SnackbarMessage>>(Key);
        if (items is null || items.Count == 0)
        {
            return;
        }

        foreach (var item in items)
        {
            snackbar.Add(item.Message, item.Severity);
        }

        await localStorage.RemoveItemAsync(Key);
    }

    // keep the forPath parameter for compatibility but ignore it
    public async ValueTask AddAfterReloadAsync(string message, Severity severity = Severity.Normal)
    {
        var items = await localStorage.GetItemAsync<List<SnackbarMessage>>(Key) ?? [];

        items.Add(new SnackbarMessage { Message = message, Severity = severity });

        await localStorage.SetItemAsync(Key, items);
    }
}
