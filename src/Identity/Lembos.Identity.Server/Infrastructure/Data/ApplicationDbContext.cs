using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

// ReSharper disable ClassNeverInstantiated.Global

namespace Lembos.Identity.Server.Infrastructure.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) :
    IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options),
    IDataProtectionKeyContext,
    IWorkflowTriggerContext
{
    /// <summary>
    /// The Identity store schema this context is mapped against, shared by the host and the design-time factory.
    /// </summary>
    /// <remarks>
    /// The base context reads the version only from <c>IdentityOptions</c>, and v3 adds <c>AspNetUserPasskeys</c>. A
    /// context built without it maps the older schema, and its migration misses a table the service writes to.
    /// </remarks>
    public static readonly Version IdentitySchemaVersion = IdentitySchemaVersions.Version3;

    /// <summary>
    /// The Data Protection key ring. Kept here rather than in the cache, because losing these keys invalidates every
    /// cookie, antiforgery token and password-reset token in flight.
    /// </summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    /// <summary>Workflow starts this service owes.</summary>
    /// <remarks>
    /// An invited person's first sign-in, a directory member arriving at sign-in, and each message this server owes.
    /// The workflows start after the commit, through the same table and dispatcher as the Orchestrator's, so none acts
    /// on a change that failed to save (ADR007).
    /// </remarks>
    public DbSet<WorkflowTrigger> WorkflowTriggers => Set<WorkflowTrigger>();

    /// <summary>Each browser's sign-in to this server, so a person can see them and end one.</summary>
    public DbSet<BrowserSession> BrowserSessions => Set<BrowserSession>();

    /// <summary>How the directory's last read went, for a refused sign-in to report.</summary>
    public DbSet<DirectoryStatus> DirectoryStatuses => Set<DirectoryStatus>();

    /// <summary>Account email owed until the Worker has sent it.</summary>
    public DbSet<OutgoingMail> OutgoingMail => Set<OutgoingMail>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Unique, and filtered to rows that have one: the column is null for every person and for a service
        // account not yet issued a credential, and a plain unique index would let only one of those exist.
        // Uniqueness is what lets the token endpoint resolve a client to exactly one account — without it a
        // duplicated client id would mint tokens for whichever row the query happened to return first.
        builder.Entity<ApplicationUser>()
            .HasIndex(user => user.ClientId)
            .IsUnique()
            .HasFilter("\"ClientId\" IS NOT NULL");

        // Owned by the package that dispatches from it, so both services get an identical table — the claim
        // is raw SQL naming these columns, and a service free to map them differently would compile, migrate,
        // and then fail on a statement it never wrote.
        builder.AddWorkflowTriggers();

        // Read by account, never across accounts: the page lists one person's, and pruning is per person at their
        // next sign-in.
        builder.Entity<BrowserSession>().HasIndex(session => session.UserId);
    }
}

/// <summary>The lifecycle status of an account.</summary>
public enum UserStatus
{
    /// <summary>The person has been invited but has not yet accepted the invitation.</summary>
    Invited = 0,

    Active = 1,

    /// <summary>The account has been archived and may not sign in.</summary>
    Disabled = 2
}
