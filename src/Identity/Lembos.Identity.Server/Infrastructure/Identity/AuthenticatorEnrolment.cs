using System.Text;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// An authenticator app as a second factor for a password account: its key, confirming it, its recovery
/// codes, and turning it off.
/// </summary>
/// <remarks>
/// One service for the account page's sheet and the enrolment page an administrator is sent to, so the two cannot
/// disagree about what confirms an authenticator or what a recovery code looks like. The mechanism is ASP.NET Core
/// Identity's own (<see cref="TokenOptions.DefaultAuthenticatorProvider"/>), and nothing here re-implements it.
/// </remarks>
internal sealed class AuthenticatorEnrolment(
    UserManager<ApplicationUser> users,
    IOptions<IdentityServerConfig> config)
{
    public const int RecoveryCodeCount = 10;

    /// <summary>The key an authenticator app is set up with, generated the first time it is asked for.</summary>
    /// <remarks>Kept until confirmed, so a person who reloads after scanning it still holds a matching code.</remarks>
    public async Task<AuthenticatorKey> KeyAsync(ApplicationUser user)
    {
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            await users.ResetAuthenticatorKeyAsync(user);
            key = await users.GetAuthenticatorKeyAsync(user)
                  ?? throw new InvalidOperationException("The authenticator key was not stored.");
        }

        var issuer = config.Value.Identity.Login.SecondFactor.IssuerName;
        var email = await users.GetEmailAsync(user) ?? await users.GetUserNameAsync(user) ?? user.Id.ToString();

        // The format Google Authenticator's key URI documents, which every authenticator app reads: the issuer
        // in the label and again as a parameter, because older apps read one and newer ones the other.
        var uri = $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(email)}"
                  + $"?secret={key}&issuer={Uri.EscapeDataString(issuer)}&digits=6";

        return new AuthenticatorKey(Grouped(key), key, uri);
    }

    /// <summary>
    /// Turns the second factor on if <paramref name="code"/> is the authenticator's current code, and returns the
    /// recovery codes — the only time they are shown.
    /// </summary>
    /// <remarks>
    /// Not counted towards lockout: the key is on screen, so a wrong code is a typo or a drifted clock.
    /// </remarks>
    public async Task<SecondFactorChange> ConfirmAsync(ApplicationUser user, string code)
    {
        if (await users.GetTwoFactorEnabledAsync(user))
            return SecondFactorChange.Refused("An authenticator is already enrolled.");

        if (!IsAuthenticatorCode(code, out var digits)
            || !await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, digits))
        {
            return SecondFactorChange.Refused(
                "That code does not match. Enter the six digits your app shows now; if it keeps failing, check "
                + "the phone's clock is set automatically.");
        }

        var enabled = await users.SetTwoFactorEnabledAsync(user, true);
        if (!enabled.Succeeded)
            return SecondFactorChange.Refused(Describe(enabled));

        return SecondFactorChange.Done(await NewRecoveryCodesAsync(user));
    }

    /// <summary>Replaces the recovery codes, so the ones shown before no longer work.</summary>
    public async Task<SecondFactorChange> RegenerateRecoveryCodesAsync(ApplicationUser user)
    {
        if (!await users.GetTwoFactorEnabledAsync(user))
            return SecondFactorChange.Refused("Recovery codes belong to an enrolled authenticator.");

        return SecondFactorChange.Done(await NewRecoveryCodesAsync(user));
    }

    /// <summary>
    /// Turns the second factor off, given the authenticator's current code or an unused recovery code.
    /// </summary>
    /// <remarks>
    /// A code is asked for even though the person is signed in, because an unattended browser is the case a second
    /// factor exists for. The key and the remaining recovery codes are reset too, so the entry left in the old app
    /// stops matching. An administrator under the rule may also turn it off, to move to a new phone.
    /// </remarks>
    public async Task<SecondFactorChange> TurnOffAsync(ApplicationUser user, string code)
    {
        if (!await users.GetTwoFactorEnabledAsync(user))
            return SecondFactorChange.Refused("No authenticator is enrolled.");

        var accepted = IsAuthenticatorCode(code, out var digits)
            ? await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, digits)
            : (await users.RedeemTwoFactorRecoveryCodeAsync(user, RecoveryCode(code))).Succeeded;

        if (!accepted)
            return SecondFactorChange.Refused("That code does not match a current code or an unused recovery code.");

        var disabled = await users.SetTwoFactorEnabledAsync(user, false);
        if (!disabled.Succeeded)
            return SecondFactorChange.Refused(Describe(disabled));

        await users.ResetAuthenticatorKeyAsync(user);
        await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);

        return SecondFactorChange.Done([]);
    }

    /// <summary>Whether <paramref name="input"/> reads as an authenticator code, ignoring spaces and dashes.</summary>
    /// <remarks>Lets one box take either: six digits is a code, anything else is tried as a recovery code.</remarks>
    public static bool IsAuthenticatorCode(string? input, out string code)
    {
        code = new string((input ?? "").Where(character => !char.IsWhiteSpace(character) && character != '-').ToArray());
        return code is { Length: 6 } && code.All(char.IsAsciiDigit);
    }

    /// <summary>A recovery code as the store holds it, however it was typed.</summary>
    /// <remarks>
    /// Identity issues them as two groups of five upper-case characters joined by a dash and compares them
    /// exactly, so lower case, spaces or a missing dash would otherwise fail a code that is right.
    /// </remarks>
    public static string RecoveryCode(string? input)
    {
        var compact = new string((input ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return compact.Length == 10 ? $"{compact[..5]}-{compact[5..]}" : compact;
    }

    private async Task<IReadOnlyList<string>> NewRecoveryCodesAsync(ApplicationUser user) =>
        [.. await users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount) ?? []];

    private static string Grouped(string key)
    {
        var grouped = new StringBuilder();
        for (var i = 0; i < key.Length; i += 4)
        {
            if (i > 0) grouped.Append(' ');
            grouped.Append(key.AsSpan(i, Math.Min(4, key.Length - i)));
        }

        return grouped.ToString().ToLowerInvariant();
    }

    private static string Describe(IdentityResult result) =>
        string.Join(" ", result.Errors.Select(error => error.Description));
}

/// <summary>The key to set an authenticator app up with: typed, or scanned from <see cref="Uri"/>.</summary>
/// <param name="SharedKey">The key as a person reads it: lower case, in groups of four.</param>
/// <param name="Secret">The key as an app takes it when pasted: the base32 text, unbroken.</param>
public sealed record AuthenticatorKey(string SharedKey, string Secret, string Uri);

/// <summary>What changing an account's second factor came to, and the recovery codes to show once if any.</summary>
internal sealed record SecondFactorChange(bool Succeeded, string? Error, IReadOnlyList<string> RecoveryCodes)
{
    public static SecondFactorChange Done(IReadOnlyList<string> recoveryCodes) => new(true, null, recoveryCodes);

    public static SecondFactorChange Refused(string error) => new(false, error, []);
}
