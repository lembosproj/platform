using Lembos.Components.Icons;
using Lembos.Components.Services;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Components.Pages.Home.Dialogs;
using Lembos.Identity.Server.Components.Shared;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using MudBlazor;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Components.Pages.Home;

[Authorize]
public partial class Index : ComponentBase, IDisposable
{
    [Inject] public required ILogger<Index> Logger { get; set; }
    [Inject] public required UserManager<ApplicationUser> UserManager { get; set; }
    [Inject] public required SignInManager<ApplicationUser> SignInManager { get; set; }
    [Inject] public required IOpenIddictApplicationManager ApplicationManager { get; set; }
    [Inject] public required NavigationManager NavigationManager { get; set; }
    [Inject] public required ApplicationDbContext DbContext { get; set; }
    [Inject] public required IDialogService DialogService { get; set; }
    [Inject] public required BreadcrumbService Breadcrumbs { get; set; }
    [Inject] internal AdministratorSecondFactor Administrators { get; set; } = null!;
    [Inject] public required IOptions<IdentityServerConfig> Configuration { get; set; }
    [CascadingParameter] public required Task<AuthenticationState> AuthenticationState { get; set; }

    private bool IsAuthenticated { get; set; }
    private string? DisplayName { get; set; }
    private string? UserEmail { get; set; }
    private List<string> UserRoles { get; set; } = [];
    private string? ManagedBy { get; set; }
    private string? AccountStatus { get; set; }

    /// <summary>
    /// This person's Portal page, where the platform's side of them lives; null when there is no Portal.
    /// </summary>
    private string? PortalProfileUrl { get; set; }
    private List<AuthorizedClient>? Clients { get; set; }
    private List<SignInMethod>? Methods { get; set; }

    private ApplicationUser? _user;

    /// <summary>
    /// This browser's session (the cookie's <c>sid</c>), so the sessions card can say which is this one.
    /// </summary>
    private string? SessionId { get; set; }

    private bool _dialogShowing;

    /// <summary>Set once the page has read everything it shows; a sheet named in the address waits for it.</summary>
    /// <remarks>
    /// The sheets share this circuit's DbContext and query it as they open. The first render can come while the page is
    /// still loading, for example on "/?dialog=external-logins" from a provider's callback. A sheet that queried then,
    /// beside the page's own query, would be refused by the context, and the circuit would fail.
    /// </remarks>
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
            ShowDialogWhenInQuery(NavigationManager, new LocationChangedEventArgs(NavigationManager.Uri, false));
    }

    protected override async Task OnInitializedAsync()
    {
        NavigationManager.LocationChanged += ShowDialogWhenInQuery;

        try
        {
            await LoadAsync();
        }
        finally
        {
            _loaded.TrySetResult();
        }
    }

    private async Task LoadAsync()
    {
        Breadcrumbs.Set(new BreadcrumbItem("Account", href: null, disabled: true,
            icon: LembosIcons.Ui.ManageAccount));

        var authState = await AuthenticationState;
        IsAuthenticated = authState.User.Identity is { IsAuthenticated: true };

        if (!IsAuthenticated)
            return;

        var user = await UserManager.GetUserAsync(authState.User);
        if (user is null)
        {
            IsAuthenticated = false;
            return;
        }

        _user = user;
        SessionId = ServiceAccountSignInManager.SessionId(authState.User);
        DisplayName = user.DisplayName;
        UserEmail = await UserManager.GetEmailAsync(user);
        UserRoles = [.. await UserManager.GetRolesAsync(user)];

        // Who owns the account's details decides what this page offers, so it is said rather than left to be
        // inferred from which cards are missing.
        ManagedBy = user.IsDirectorySourced ? $"{user.DirectoryProvider} directory" : "This installation";
        AccountStatus = user.Status.ToString();

        await LoadSignInMethodsAsync(user);

        Clients = [];
        Func<IQueryable<object>, IQueryable<object>> query = apps => apps;

        // Materialised before the loop rather than streamed through it. ListAsync yields straight off an open
        // data reader, and this component shares one scoped DbContext with everything else on the circuit —
        // including the dialogs, which query on initialise. A dialog opening while this stream was still open
        // (arriving at "/?dialog=passkeys" does exactly that) issued a second command on the same connection
        // and closed the reader underneath this loop, failing the whole page with "The reader is closed".
        var applications = await ApplicationManager.ListAsync(query, CancellationToken.None).ToListAsync();

        foreach (var app in applications)
        {
            var type = await ApplicationManager.GetApplicationTypeAsync(app);
            if (type != OpenIddictConstants.ApplicationTypes.Web)
                continue;

            var clientId = await ApplicationManager.GetClientIdAsync(app) ?? string.Empty;

            // A client that requires a role this person lacks would refuse them on arrival — Temporal's web UI,
            // for anyone but an administrator — so it is not offered.
            if (Configuration.Value.OpenIdConnect.Applications.TryGetValue(clientId, out var registered)
                && !registered.Admits(UserRoles))
            {
                continue;
            }

            var displayName = await ApplicationManager.GetDisplayNameAsync(app) ?? clientId;
            var redirectUris = await ApplicationManager.GetRedirectUrisAsync(app);

            // The application's origin, not the redirect URI it is registered with: that is where a sign-in is
            // returned to, which for the Portal happens to be its root and for Temporal's web UI is the callback
            // that expects a code — a page that fails when opened from a link.
            if (redirectUris.Select(redirect => Uri.TryCreate(redirect, UriKind.Absolute, out var uri) ? uri : null)
                    .FirstOrDefault(uri => uri is not null) is not { } address)
            {
                continue;
            }

            var origin = address.GetLeftPart(UriPartial.Authority);
            Clients.Add(new AuthorizedClient
            {
                ClientId = clientId,
                Name = displayName,
                Url = origin + "/",
                Address = address.Authority
            });

            if (clientId == AppLogo.PortalClientId)
                PortalProfileUrl = $"{origin}/organization/users/{user.Id}";
        }
    }

    /// <summary>
    /// Each way this account signs in or is acted for, with whether it is set up and what managing it means.
    /// </summary>
    /// <remarks>Read again whenever a sheet closes, because the sheets change what these show.</remarks>
    private async Task LoadSignInMethodsAsync(ApplicationUser user)
    {
        // Read from the account rather than from the mode. They agree in every deployment except one that
        // matters: the bootstrap administrator is seeded locally so a fresh installation can be configured
        // before any directory is connected, and they keep their password in directory-sourced mode. Gating on
        // the mode would take it away from the only account able to fix a misconfigured directory.
        var directorySourced = user.IsDirectorySourced;

        var emailConfirmed = await UserManager.IsEmailConfirmedAsync(user);
        var hasPassword = await UserManager.HasPasswordAsync(user);
        var passkeys = directorySourced ? 0 : (await UserManager.GetPasskeysAsync(user)).Count;
        var hasAuthenticator = await UserManager.GetTwoFactorEnabledAsync(user);
        var recoveryCodes = hasAuthenticator ? await UserManager.CountRecoveryCodesAsync(user) : 0;
        var mustHaveAuthenticator = Administrators.Required
                                    && await UserManager.IsInRoleAsync(user, BuiltInRoles.AdministratorName);
        var providers = (await SignInManager.GetExternalAuthenticationSchemesAsync()).Any();
        var logins = await UserManager.GetLoginsAsync(user);

        // ── What this page offers ──
        //
        // No name or address editing, in either mode. Identity holds a *copy* of both: the platform owns them
        // when it manages its own users, and the directory owns them otherwise. An edit form here would take a
        // change and have it reverted by the next reconciliation, which is worse than not offering it.
        //
        // Credential cards appear only for an account that may hold a credential. A directory-sourced account
        // may not — a password or passkey would outlive the membership that is supposed to gate access, which
        // DirectorySourcedUserManager refuses — so offering them would be offering a refusal.
        //
        // Each card says whether the thing is set up, in a colour only when that matters: green when it is, the
        // attention colour when its absence is a problem — an unconfirmed address, an administrator without
        // their required authenticator — and no colour for something optional that is simply not in use.
        List<SignInMethod> methods =
        [
            new()
            {
                Name = "Email",
                Icon = LembosIcons.Ui.Email,
                Tone = Color.Info,
                Status = emailConfirmed ? "Confirmed" : "Not confirmed",
                StatusColor = emailConfirmed ? Color.Success : Color.Warning,
                Description = emailConfirmed
                    ? $"Password resets and notices go to {UserEmail}."
                    : $"Confirm {UserEmail} so a password reset can reach you.",
                // The sheet's one action is sending the confirmation again, which a confirmed address has no use for:
                // no button, rather than a disabled one beside "Confirmed" that reads as a step still owed.
                Action = emailConfirmed ? null : "Confirm",
                OnClick = () => AddDialogQuery(ManageDialogs.Verification)
            }
        ];

        if (!directorySourced)
        {
            methods.Add(new SignInMethod
            {
                Name = "Password",
                Icon = LembosIcons.Ui.Password,
                Tone = Color.Warning,
                Status = hasPassword ? "Set" : "Not set",
                StatusColor = hasPassword ? Color.Success : Color.Default,
                Description = hasPassword
                    ? "Sign in with your address and a password."
                    : "You sign in without one. Set one to have a way in besides your passkeys.",
                Action = hasPassword ? "Change" : "Set",
                OnClick = () => AddDialogQuery(ManageDialogs.Password)
            });

            methods.Add(new SignInMethod
            {
                Name = "Passkeys",
                Icon = LembosIcons.Ui.Passkey,
                Tone = Color.Success,
                Status = passkeys switch { 0 => "None", 1 => "1 passkey", var count => $"{count} passkeys" },
                StatusColor = passkeys > 0 ? Color.Success : Color.Default,
                Description = "Sign in with your device's fingerprint, face or PIN instead of a password.",
                Action = passkeys > 0 ? "Manage" : "Add",
                OnClick = () => AddDialogQuery(ManageDialogs.Passkeys)
            });

            // Only beside a password: it is the password's second factor, and asked for after nothing it
            // would protect nothing.
            if (hasPassword)
            {
                methods.Add(new SignInMethod
                {
                    Name = "Authenticator app",
                    Icon = LembosIcons.Ui.Lock,
                    Tone = Color.Info,
                    Status = hasAuthenticator ? "On" : mustHaveAuthenticator ? "Required" : "Off",
                    StatusColor = hasAuthenticator ? Color.Success : mustHaveAuthenticator ? Color.Warning : Color.Default,
                    Description = hasAuthenticator
                        ? recoveryCodes switch
                        {
                            0 => "Asked for after your password. No recovery codes left — make new ones.",
                            1 => "Asked for after your password. One recovery code left.",
                            var count => $"Asked for after your password. {count} recovery codes left."
                        }
                        : mustHaveAuthenticator
                            ? "Administrators need a code from their phone after their password."
                            : "Add a code from your phone to your password.",
                    Action = hasAuthenticator ? "Manage" : "Set up",
                    OnClick = () => AddDialogQuery(ManageDialogs.Authenticator)
                });
            }
        }

        // Not offered to the bootstrap administrator, who signs in with its password only: it is the way in when a
        // directory or its sign-in is broken (ADR010), and linked to a directory identity, a directory read took it for
        // a leaver and archived it. A login it already has is still listed, so it can be removed.
        if ((providers && !SeededPrincipals.Contains(user.Id)) || logins.Count > 0)
        {
            var names = string.Join(", ", logins.Select(login => login.ProviderDisplayName ?? login.LoginProvider));
            methods.Add(new SignInMethod
            {
                Name = "External logins",
                Icon = LembosIcons.Ui.Linked,
                Tone = Color.Tertiary,
                Status = logins.Count > 0 ? "Linked" : "None",
                StatusColor = logins.Count > 0 ? Color.Success : Color.Default,
                Description = logins.Count > 0
                    ? $"You can also sign in through {names}."
                    : "Sign in through another provider you already use.",
                Action = logins.Count > 0 ? "Manage" : "Link",
                OnClick = () => AddDialogQuery(ManageDialogs.ExternalLogins)
            });
        }

        Methods = methods;
    }

    private void AddDialogQuery(string dialog)
    {
        var uri = new Uri(NavigationManager.Uri);
        var basePath = uri.GetLeftPart(UriPartial.Path);
        var newUri = QueryHelpers.AddQueryString(basePath, ManageDialogs.QueryKey, dialog);
        NavigationManager.NavigateTo(newUri, replace: true);
    }

    private void RemoveDialogQuery()
    {
        var uri = new Uri(NavigationManager.Uri);
        var basePath = uri.GetLeftPart(UriPartial.Path);
        var query = QueryHelpers.ParseQuery(uri.Query);
        if (!query.ContainsKey(ManageDialogs.QueryKey))
        {
            return;
        }

        // Other parameters are kept, but not the status a sheet was opened with: it described what had just
        // happened, and left on the address it would be announced again by a reload.
        var remaining = query
            .Where(kvp => kvp.Key != ManageDialogs.QueryKey && kvp.Key != ManageDialogs.StatusKey)
            .ToDictionary(kvp => kvp.Key, string? (kvp) => kvp.Value.ToString());

        var newUri = basePath;
        if (remaining.Count > 0)
        {
            newUri = QueryHelpers.AddQueryString(basePath, remaining);
        }

        NavigationManager.NavigateTo(newUri, replace: true);
    }

    private async void ShowDialogWhenInQuery(object? sender, LocationChangedEventArgs e)
    {
        try
        {
            if (sender is not NavigationManager _) return;
            // avoid opening multiple dialogs concurrently
            if (_dialogShowing) return;

            var uri = new Uri(e.Location);
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (!query.TryGetValue(ManageDialogs.QueryKey, out var dialogValue))
                return;

            var dialog = dialogValue.ToString();
            if (string.IsNullOrWhiteSpace(dialog))
                return;

            _dialogShowing = true;
            await _loaded.Task;

            var dialogRef = dialog.ToLowerInvariant() switch
            {
                ManageDialogs.Verification => await DialogService.ShowAsync<Verification>(
                    title: null,
                    parameters: new DialogParameters<Verification> { { x => x.User, _user } },
                    options: new DialogOptions { BackdropClick = false }),
                ManageDialogs.Password => await DialogService.ShowAsync<Password>(
                    title: null,
                    parameters: new DialogParameters<Password> { { x => x.User, _user } },
                    options: new DialogOptions { BackdropClick = false }),
                ManageDialogs.Passkeys => await DialogService.ShowAsync<Passkeys>(
                    title: null,
                    parameters: new DialogParameters<Passkeys>
                    {
                        { x => x.User, _user },
                        { x => x.AddStatus, query.TryGetValue(ManageDialogs.StatusKey, out var status) ? status.ToString() : null }
                    },
                    options: new DialogOptions { BackdropClick = false }),
                ManageDialogs.Authenticator => await DialogService.ShowAsync<Authenticator>(
                    title: null,
                    parameters: new DialogParameters<Authenticator> { { x => x.User, _user } },
                    options: new DialogOptions { BackdropClick = false, CloseOnEscapeKey = false }),
                ManageDialogs.ExternalLogins => await DialogService.ShowAsync<ExternalLogins>(
                    title: null,
                    parameters: new DialogParameters<ExternalLogins> { { x => x.User, _user } },
                    options: new DialogOptions { BackdropClick = false }),
                _ => null
            };
            if (dialogRef is not null)
            {
                var result = await dialogRef.Result;

                // The authenticator sheet moved the security stamp, which this session's cookie still carries the
                // old value of. Refreshed over HTTP, the one place a cookie can be written, and the page reloads
                // with it — which also redraws the card the change was about.
                if (dialog.Equals(ManageDialogs.Authenticator, StringComparison.InvariantCultureIgnoreCase)
                    && result is { Canceled: false, Data: true })
                {
                    RefreshSignIn();
                    return;
                }

                if (_user is not null)
                {
                    await LoadSignInMethodsAsync(_user);
                    StateHasChanged();
                }
            }

            // ensure query is cleared after the dialog closes
            RemoveDialogQuery();
            _dialogShowing = false;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Error showing dialog from query parameter");
            // be resilient to errors; ensure dialog state is reset and query is cleared
        }
    }

    /// <summary>Re-issues this browser's cookie after its security stamp moved, and reloads the page with it.</summary>
    private void RefreshSignIn() =>
        NavigationManager.NavigateTo("/account/refresh-signin?returnUrl=%2F", forceLoad: true);

    private void NavigateToLogin()
    {
        NavigationManager.NavigateTo("/account/login", forceLoad: true);
    }

    /// <summary>One way of signing in, or of being acted for, as its card shows it.</summary>
    private sealed class SignInMethod
    {
        public string Name { get; init; } = string.Empty;
        public string Icon { get; init; } = string.Empty;

        /// <summary>The colour of its glyph's tile, one per type of credential.</summary>
        public Color Tone { get; init; } = Color.Primary;

        /// <summary>Whether it is set up, in one or two words.</summary>
        public string Status { get; init; } = string.Empty;

        public Color StatusColor { get; init; } = Color.Default;
        public string Description { get; init; } = string.Empty;

        /// <summary>
        /// The verb on its button: what managing it means in its current state. None where its state leaves nothing
        /// to do.
        /// </summary>
        public string? Action { get; init; } = "Manage";

        public Action OnClick { get; init; } = () => { };
    }

    public sealed class AuthorizedClient
    {
        public string ClientId { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Url { get; init; } = string.Empty;

        /// <summary>Where it lives, as a person recognises it: the host, without the callback path.</summary>
        public string Address { get; init; } = string.Empty;
    }

    private static class ManageDialogs
    {
        public const string QueryKey = "dialog";
        public const string StatusKey = "status";
        public const string Verification = "verification";
        public const string Password = "password";
        public const string Passkeys = "passkeys";
        public const string Authenticator = "authenticator";
        public const string ExternalLogins = "external-logins";
    }

    public void Dispose()
    {
        NavigationManager.LocationChanged -= ShowDialogWhenInQuery;
    }
}
