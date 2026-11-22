using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace Lembos.Identity.Server.Infrastructure.Data;

/// <summary>An account, and nothing more.</summary>
/// <remarks>
/// Identity holds only what it needs to authenticate someone and to say who was authenticated. Profile data belongs to
/// the Orchestrator, which owns the platform's view of a person (ADR002), so the two never disagree.
/// </remarks>
public class ApplicationUser : IdentityUser<Guid>
{
    /// <summary>The name shown to the user and issued as the <c>name</c> claim.</summary>
    [MaxLength(64)]
    public required string DisplayName { get; set; }

    /// <summary>Decides sign-in, so it is held here although the Orchestrator holds a status of its own.</summary>
    public UserStatus Status { get; set; } = UserStatus.Invited;

    /// <remarks>
    /// Machines share the table with people so that every token's subject is an account id. Introspection, the claims
    /// transformation and the Orchestrator's principal all need the subject to parse as a <see cref="Guid"/>. A client
    /// id would fail that check, and the token would carry no permissions without any error.
    /// </remarks>
    public AccountType Type { get; set; } = AccountType.Human;

    /// <summary>
    /// For a <see cref="AccountType.Service"/> account, the OAuth client that authenticates as it. Null for a person,
    /// and for a service account that has no credential yet.
    /// </summary>
    /// <remarks>
    /// Unique where present. How the client proves itself is the OpenIddict application's concern, not the account's.
    /// </remarks>
    [MaxLength(100)]
    public string? ClientId { get; set; }

    /// <summary>
    /// The external directory this account was provisioned from, or null when a person created it here.
    /// </summary>
    /// <remarks>
    /// Recorded, not inferred from an external login: unlinking that login is what the guards refuse, so the inference
    /// would fail in exactly that case. It names the provider because it must match the login provider for the sync to
    /// recognise the account as its own. It is never cleared: a person who leaves the directory is archived, not given
    /// a password as a local account.
    /// </remarks>
    [MaxLength(64)]
    public string? DirectoryProvider { get; set; }

    public bool IsDirectorySourced => !string.IsNullOrEmpty(DirectoryProvider);

    /// <summary>For a <see cref="AccountType.Service"/> account, whether it may act only on behalf of a user.</summary>
    /// <remarks>
    /// When set, a <c>client_credentials</c> request is refused, and the account gets a token only through token
    /// exchange, with the intersection of its own authority and the user's (ADR006). An AI agent is such an account, so
    /// every action it takes stays attributable to the person who asked for it.
    /// </remarks>
    public bool RequiresDelegation { get; set; }

    /// <summary>
    /// The newest concurrency token of the Orchestrator's record of this person that a push to this account was read
    /// at. Null before any push.
    /// </summary>
    /// <remarks>
    /// Syncs for one person can overlap, so one that read the person present can arrive after one that read them gone.
    /// A push read at an older token changes nothing, so the newer read wins whichever write lands last (ADR007).
    /// </remarks>
    public long? SyncedConcurrencyToken { get; set; }
}

/// <summary>Whether an account is a person or a machine.</summary>
/// <remarks>
/// A plain column, not a type hierarchy: it changes which sign-in paths are open, not what the row holds.
/// </remarks>
public enum AccountType
{
    Human = 0,

    /// <summary>A machine: CI, an integration, an AI agent. It authenticates only as an OAuth client.</summary>
    Service = 1
}
