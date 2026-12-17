using Lembos.Core;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

/// <summary>
/// An entity's documentation: where it is kept, the last snapshot read from there, and the reads asked for and running.
/// One per catalog entity or blueprint that has a source.
/// </summary>
/// <remarks>
/// <para>
/// <b>An aggregate of its own, not a field of the entity.</b> The Worker records every read here, and a read recorded
/// on the entity would contend with its owner's edits on the entity's concurrency token.
/// </para>
/// <para>
/// <b>One read at a time, asked for as a check is asked for</b> (ADR018). An ask made while a read runs is about a
/// change the read may not have seen, so it stays open after that read ends, and the next read is made from it. A
/// read is never made on a schedule: a change is a merge, which a push or a person's refresh already says.
/// </para>
/// <para>
/// <b>A new snapshot replaces the last only when a read succeeds.</b> A failed read is recorded beside the snapshot,
/// which is still shown.
/// </para>
/// </remarks>
public class Documentation : AuditableEntity<Principal>, IAggregateRoot
{
    /// <summary>The types of entity that have documentation.</summary>
    public static readonly IReadOnlyList<string> SubjectTypes =
    [
        CatalogEntityTypes.BusinessDomain,
        CatalogEntityTypes.SoftwareSystem,
        CatalogEntityTypes.Component,
        CatalogEntityTypes.Api,
        CatalogEntityTypes.Resource,
        InfrastructureEntityTypes.Blueprint
    ];

    /// <summary>
    /// How long a read may run before it is taken for lost and the next is made. Well past the Worker's own timeout,
    /// so a read that is only slow is never run twice.
    /// </summary>
    public static readonly TimeSpan ReadAbandonedAfter = TimeSpan.FromMinutes(30);

    /// <summary>The entity the documentation is about.</summary>
    public EntityRef Subject { get; private set; } = null!;

    /// <summary>Where it is read from. Null once the source is removed.</summary>
    public DocumentationSource? Source { get; private set; }

    /// <summary>The last successful read. Null until one succeeds, and once the source is removed.</summary>
    public DocumentationSnapshot? Snapshot { get; private set; }

    /// <summary>The last read, when it failed. Cleared by the next read that succeeds.</summary>
    public DocumentationReadFailure? LastFailure { get; private set; }

    /// <summary>When a read was last asked for that no read has ended for. Null when nothing is asked.</summary>
    public DateTimeOffset? ReadRequestedAt { get; private set; }

    /// <summary>The read running now; null when none runs.</summary>
    public Guid? ReadId { get; private set; }

    public DateTimeOffset? ReadStartedAt { get; private set; }

    /// <summary>The last ask the running read was made for. An ask after it stays open when the read ends.</summary>
    public DateTimeOffset? ReadAskedUpTo { get; private set; }

    /// <summary>The read the last <see cref="StartRead"/> replaced; held only until this aggregate is saved.</summary>
    private Guid? _replacedReadId;

    /// <summary>
    /// The reads whose files the store must keep: the snapshot's, and a read just replaced, which may yet be recorded.
    /// The files of every other read can be removed.
    /// </summary>
    public IReadOnlyCollection<Guid> KeptReads =>
        [.. new[] { Snapshot?.ReadId, _replacedReadId, ReadId }.OfType<Guid>().Distinct()];

    /// <summary>Whether a read is asked for or running, so a page says the documentation is being read.</summary>
    public bool IsReading => ReadRequestedAt is not null || ReadId is not null;

    // EF Core
    protected Documentation() { }

    private Documentation(EntityRef subject, Guid? actorId) : base(actorId)
    {
        Subject = subject;
    }

    /// <summary>The documentation of <paramref name="subject"/>, with no source yet.</summary>
    public static Documentation Of(EntityRef subject, Guid? actorId)
    {
        ArgumentNullException.ThrowIfNull(subject);

        if (!SubjectTypes.Contains(subject.Type))
        {
            throw new OrchestratorDomainException(
                $"{Article.CapitalBefore(subject.Type)} has no documentation. Expected one of: {string.Join(", ", SubjectTypes)}.");
        }

        return new Documentation(subject, actorId);
    }

    // ── The source ──

    /// <summary>
    /// Sets where the documentation is read from, and asks for a read of it. Removing it removes the documentation
    /// shown: nothing says it is still the entity's.
    /// </summary>
    /// <remarks>
    /// A changed source keeps the last snapshot until a read of the new one succeeds, and the snapshot says which source
    /// it was read from. The same source again changes nothing: asking for a new read is <see cref="RequestRead"/>.
    /// </remarks>
    public void SetSource(DocumentationSource? source, Guid actorId)
    {
        RequireActor(actorId);

        if (Equals(Source, source))
            return;

        var previous = Source;
        Source = source;
        LastFailure = null;

        if (source is null)
        {
            Snapshot = null;
            ReadRequestedAt = null;
        }

        Touch(actorId);
        RaiseDomainEvent(new DocumentationSourceChangedDomainEvent(
            Id, Subject.Type, Subject.Id, previous?.ToString(), source?.ToString()));

        if (source is not null)
            Ask();
    }

    // ── Reads ──

    /// <summary>Asks for the source to be read again, whatever the last read found.</summary>
    public void RequestRead(Guid actorId)
    {
        RequireActor(actorId);

        if (Source is null)
            throw new OrchestratorDomainException("No documentation source is set, so there is nothing to read.");

        Touch(actorId);
        Ask();
    }

    /// <summary>
    /// Starts the read an open ask waits for, and returns its id. Null when nothing is asked, or while another read
    /// runs: its end makes the next one.
    /// </summary>
    /// <remarks>
    /// A read running longer than <see cref="ReadAbandonedAfter"/> is taken for lost, and replaced. It may still be
    /// recorded before the start is saved, so <see cref="KeptReads"/> keeps its files as well as the snapshot's.
    /// </remarks>
    public Guid? StartRead(DateTimeOffset now)
    {
        if (ReadRequestedAt is not { } askedAt)
            return null;

        if (ReadId is not null && ReadStartedAt > now - ReadAbandonedAfter)
            return null;

        if (Source is null)
        {
            ReadRequestedAt = null;
            Touch(null);
            return null;
        }

        _replacedReadId = ReadId;
        ReadId = Guid.CreateVersion7();
        ReadStartedAt = now;
        ReadAskedUpTo = askedAt;
        Touch(null);
        RaiseDomainEvent(new DocumentationReadStartedDomainEvent(Id, Subject.Type, Subject.Id, ReadId.Value));

        return ReadId;
    }

    /// <summary>
    /// Takes what read <paramref name="readId"/> found as the documentation, and ends that read.
    /// </summary>
    /// <returns>
    /// False where the read is not the one running, which is a retry of one already recorded or a read replaced since,
    /// or where it read a source that is no longer set. Nothing is taken then.
    /// </returns>
    public bool CompleteRead(
        Guid readId,
        DocumentationSource readFrom,
        string commit,
        IReadOnlyCollection<DocumentationFile> files,
        DocumentationLimits limits,
        DateTimeOffset now,
        Guid? actorId)
    {
        ArgumentNullException.ThrowIfNull(readFrom);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(limits);

        if (ReadId != readId)
            return false;

        if (!Equals(readFrom, Source))
        {
            EndRead(actorId);
            return false;
        }

        EnsureFiles(files, limits);

        Snapshot = new DocumentationSnapshot(readId, commit, readFrom.Copy(), now, files);
        LastFailure = null;
        RaiseDomainEvent(new DocumentationReadDomainEvent(
            Id, Subject.Type, Subject.Id, Snapshot.Commit, Snapshot.Pages.Count(), readFrom.ToString()));
        EndRead(actorId);

        return true;
    }

    /// <summary>Records why read <paramref name="readId"/> failed, and ends it. The last snapshot stays.</summary>
    /// <returns>
    /// False where the read is not the one running — a retry, or a read replaced since — or where it read a source that
    /// is no longer set, whose failure says nothing about the source set now. Nothing is recorded then.
    /// </returns>
    public bool FailRead(Guid readId, DocumentationSource readFrom, string message, DateTimeOffset now, Guid? actorId)
    {
        ArgumentNullException.ThrowIfNull(readFrom);

        if (ReadId != readId)
            return false;

        if (!Equals(readFrom, Source))
        {
            EndRead(actorId);
            return false;
        }

        LastFailure = new DocumentationReadFailure(message, now, readFrom.Copy());
        RaiseDomainEvent(new DocumentationReadFailedDomainEvent(
            Id, Subject.Type, Subject.Id, LastFailure.Message, readFrom.ToString()));

        EndRead(actorId);
        return true;
    }

    private void Ask()
    {
        ReadRequestedAt = DateTimeOffset.UtcNow;
        RaiseDomainEvent(new DocumentationReadRequestedDomainEvent(Id, Subject.Type, Subject.Id, Source!.ToString()));
    }

    /// <summary>
    /// Ends the running read and closes the asks it was made for. An ask made since stays open and makes the next read.
    /// </summary>
    private void EndRead(Guid? actorId)
    {
        ReadRequestedAt = CheckAsks.Answered(ReadRequestedAt, ReadAskedUpTo);
        ReadId = null;
        ReadStartedAt = null;
        ReadAskedUpTo = null;
        Touch(actorId);

        if (ReadRequestedAt is not null && Source is not null)
        {
            RaiseDomainEvent(new DocumentationReadRequestedDomainEvent(
                Id, Subject.Type, Subject.Id, Source.ToString()));
        }
    }

    /// <summary>
    /// Refuses a snapshot whose files the folder could not hold: two at one path, a path outside the folder, a file that
    /// is neither a page nor an image, or more than the limits allow.
    /// </summary>
    private static void EnsureFiles(IReadOnlyCollection<DocumentationFile> files, DocumentationLimits limits)
    {
        foreach (var file in files)
        {
            if (string.IsNullOrWhiteSpace(file.Path)
                || file.Path.StartsWith('/')
                || file.Path.Contains('\\')
                || file.Path.Split('/').Any(segment => segment is "" or "." or ".."))
                throw new OrchestratorDomainException($"'{file.Path}' is not a path inside the documentation's folder.");

            if (!file.IsPage && !DocumentationFile.IsImagePath(file.Path))
                throw new OrchestratorDomainException($"'{file.Path}' is neither a Markdown page nor an image.");

            if (file.Bytes < 0 || file.Index < 0)
                throw new OrchestratorDomainException($"'{file.Path}' has no place or size in the snapshot.");
        }

        if (files.GroupBy(file => file.Path, StringComparer.Ordinal).FirstOrDefault(same => same.Count() > 1) is { } twice)
            throw new OrchestratorDomainException($"The snapshot names '{twice.Key}' twice.");

        if (files.GroupBy(file => file.Index).Any(same => same.Count() > 1))
            throw new OrchestratorDomainException("Two files of the snapshot are kept in one place.");

        if (limits.Exceeded(files) is { } exceeded)
            throw new OrchestratorDomainException(exceeded);
    }

    private static void RequireActor(Guid actorId)
    {
        if (actorId == Guid.Empty)
            throw new OrchestratorDomainException("Modifying user is required.");
    }
}
