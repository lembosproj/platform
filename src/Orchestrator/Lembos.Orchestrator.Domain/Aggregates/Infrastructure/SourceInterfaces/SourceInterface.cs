using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;

/// <summary>How far reading a module's interface got.</summary>
public enum SourceInterfaceState
{
    /// <summary>Nothing has been read yet. A reading that was asked for will read it.</summary>
    Unread = 1,

    /// <summary>Batches are arriving. Nothing is imported from a reading that is only partly recorded.</summary>
    Reading = 2,

    /// <summary>Every input and output the module declares is here.</summary>
    Read = 3,

    /// <summary>The artifact was found, but its interface could not be read. The message says why.</summary>
    Unreadable = 4
}

/// <summary>
/// What a blueprint version's module declares it takes and returns, read from the artifact at one digest: one row per
/// top-level input and per output. It also holds the asks for a reading and for an import into the draft.
/// </summary>
/// <remarks>Staging, never content. It is its own aggregate because the worker writes it in batches (ADR018).</remarks>
public class SourceInterface : AuditableEntity<Principal>, IAggregateRoot
{
    /// <summary>How deep an observed type is kept before an object below it is cut to <c>type: object</c>.</summary>
    public const int MaxTypeDepth = 4;

    private readonly List<ObservedInput> _inputs = [];
    private readonly List<ObservedOutput> _outputs = [];
    private readonly List<ProviderRequirement> _providers = [];

    public Guid BlueprintId { get; private set; }

    public Guid BlueprintVersionId { get; private set; }

    public EnvironmentLevel? Level { get; private set; }

    /// <summary>Where the module was read from, as the level's source writes it. Null before any reading.</summary>
    public string? ReadFrom { get; private set; }

    /// <summary>Null before any reading.</summary>
    public string? Digest { get; private set; }

    public SourceInterfaceState State { get; private set; }

    /// <summary>Why it could not be read, when it is unreadable.</summary>
    public string? Message { get; private set; }

    /// <summary>Whether the tool reports outputs of its own. Terraform does; a chart never does.</summary>
    public bool PublishesOutputs { get; private set; }

    /// <summary>
    /// When a reading was last asked for that no inspect has finished. Null when nothing is asked. An import asks for a
    /// reading too.
    /// </summary>
    public DateTimeOffset? ReadRequestedAt { get; private set; }

    /// <summary>When an import was asked for that no inspect has finished. Null when none is waiting.</summary>
    public DateTimeOffset? ImportRequestedAt { get; private set; }

    /// <summary>The person who asked for the import. The draft's change is theirs.</summary>
    public Guid? ImportRequestedById { get; private set; }

    /// <summary>The source the import was asked for, so a reading of another source never completes it.</summary>
    public string? ImportForSource { get; private set; }

    public bool ImportsInputs { get; private set; }

    public bool ImportsOutputs { get; private set; }

    public bool IsImportPending => ImportRequestedAt is not null;

    /// <summary>The import asked for, as an inspect made now carries it. Null when none is waiting.</summary>
    public InspectImport? PendingImport =>
        IsImportPending ? new InspectImport(ImportsInputs, ImportsOutputs, ImportForSource!, ImportRequestedById) : null;

    public IReadOnlyList<ObservedInput> Inputs => _inputs.AsReadOnly();

    public IReadOnlyList<ObservedOutput> Outputs => _outputs.AsReadOnly();

    /// <summary>The provider configurations the module needs. The reading's first batch carries all of them.</summary>
    public IReadOnlyList<ProviderRequirement> Providers => _providers.AsReadOnly();

    /// <summary>
    /// The providers this reading says the level's module needs, once the reading has ended, read or unreadable. Null
    /// while batches are still arriving, and before any reading.
    /// </summary>
    /// <remarks>
    /// Not an import. What a module needs is never the author's choice, so it is written to the draft whenever a
    /// reading of the level's current source finishes (ADR011).
    /// </remarks>
    public ProviderReading? ProviderReading => State switch
    {
        SourceInterfaceState.Read => new ProvidersRead(ReadFrom!, Digest!, [.. _providers]),
        SourceInterfaceState.Unreadable => new ProvidersUnreadable(ReadFrom!, Digest!, Message!),
        _ => null
    };

    // EF Core
    protected SourceInterface() { }

    private SourceInterface(Guid blueprintId, Guid versionId, EnvironmentLevel? level, Guid? actorId)
        : base(actorId)
    {
        if (level is { } named && !Enum.IsDefined(named))
            throw new OrchestratorDomainException($"Unknown level '{named}'.");

        BlueprintId = blueprintId;
        BlueprintVersionId = versionId;
        Level = level;
        State = SourceInterfaceState.Unread;
    }

    public static SourceInterface Observe(Guid blueprintId, Guid versionId, EnvironmentLevel? level, Guid? actorId) =>
        new(blueprintId, versionId, level, actorId);

    public EntityRef ToRef() => EntityRef.To(InfrastructureEntityTypes.SourceInterface, Id);

    // ── Reading ──

    /// <summary>
    /// Starts a reading at <paramref name="digest"/> and drops what an earlier reading found. A module read again is
    /// read whole, so a variable it no longer declares is not left behind.
    /// </summary>
    /// <param name="providers">All the provider configurations the module needs. They arrive with the start.</param>
    public void Begin(
        BlueprintArtifactSource readFrom,
        string digest,
        bool publishesOutputs,
        Guid? actorId,
        IEnumerable<ProviderRequirement>? providers = null)
    {
        ArgumentNullException.ThrowIfNull(readFrom);

        if (string.IsNullOrWhiteSpace(digest))
            throw new OrchestratorDomainException("A reading names the digest it was made at.");

        _inputs.Clear();
        _outputs.Clear();
        _providers.Clear();
        _providers.AddRange(providers ?? []);
        ReadFrom = readFrom.ToString();
        Digest = digest.Trim();
        PublishesOutputs = publishesOutputs;
        Message = null;
        State = SourceInterfaceState.Reading;
        Touch(actorId);

        RaiseDomainEvent(new SourceInterfaceReadingStartedDomainEvent(Id, BlueprintVersionId, Level?.ToString(), Digest));
    }

    /// <summary>Records one batch of the reading at <paramref name="digest"/>.</summary>
    /// <remarks>
    /// A batch of another reading is refused and not mixed in, because two readings at two digests are two different
    /// modules. That happens when an inspect started again while an older one was still sending. A batch this reading
    /// already holds, row for row, is an HTTP retry from the activity. It records nothing, so a retry is safe (ADR007).
    /// </remarks>
    public void Append(
        string digest,
        IEnumerable<ObservedInput> inputs,
        IEnumerable<ObservedOutput> outputs,
        Guid? actorId)
    {
        var batchInputs = inputs.ToList();
        var batchOutputs = outputs.ToList();

        if (AlreadyHolds(digest, batchInputs, batchOutputs))
            return;

        if (State != SourceInterfaceState.Reading || !string.Equals(Digest, digest?.Trim(), StringComparison.Ordinal))
        {
            throw new OrchestratorDomainException(
                $"This batch was read at {digest}, and the reading in progress is at {Digest} ({State}). Start the "
                + "reading again.");
        }

        foreach (var input in batchInputs)
        {
            if (_inputs.Any(existing => existing.Name == input.Name))
                throw new OrchestratorDomainException($"'{input.Name}' was already recorded in this reading.");

            _inputs.Add(input);
        }

        foreach (var output in batchOutputs)
        {
            if (!PublishesOutputs)
                throw new OrchestratorDomainException("A tool with no outputs of its own reports none.");

            if (_outputs.Any(existing => existing.Name == output.Name))
                throw new OrchestratorDomainException($"'{output.Name}' was already recorded in this reading.");

            _outputs.Add(output);
        }

        Touch(actorId);
    }

    /// <summary>
    /// Ends the reading once its last batch is stored. The rows must match the counts the module was read with. Fewer
    /// rows mean a reading only partly sent, and nothing is imported from one.
    /// </summary>
    public void Finish(string digest, int expectedInputs, int expectedOutputs, Guid? actorId)
    {
        if (State == SourceInterfaceState.Read && string.Equals(Digest, digest?.Trim(), StringComparison.Ordinal))
            return;

        if (State != SourceInterfaceState.Reading || !string.Equals(Digest, digest?.Trim(), StringComparison.Ordinal))
            throw new OrchestratorDomainException($"No reading at {digest} is in progress to finish; it is {State} at {Digest}.");

        if (_inputs.Count != expectedInputs || _outputs.Count != expectedOutputs)
        {
            throw new OrchestratorDomainException(
                $"The reading found {expectedInputs} inputs and {expectedOutputs} outputs, and {_inputs.Count} and "
                + $"{_outputs.Count} were recorded.");
        }

        State = SourceInterfaceState.Read;
        Touch(actorId);
        RaiseDomainEvent(new SourceInterfaceReadDomainEvent(
            Id, BlueprintVersionId, Level?.ToString(), Digest!, _inputs.Count, _outputs.Count));
    }

    /// <summary>Whether the reading at <paramref name="digest"/> already holds each batch row, unchanged.</summary>
    private bool AlreadyHolds(string digest, IReadOnlyList<ObservedInput> inputs, IReadOnlyList<ObservedOutput> outputs) =>
        State is SourceInterfaceState.Reading or SourceInterfaceState.Read
        && string.Equals(Digest, digest?.Trim(), StringComparison.Ordinal)
        && inputs.All(input => _inputs.Any(held => held.SameAs(input)))
        && outputs.All(output => _outputs.Any(held => held.SameAs(output)));

    /// <summary>The artifact was there, but its interface was unreadable. Drops what earlier readings found.</summary>
    public void MarkUnreadable(BlueprintArtifactSource readFrom, string digest, string message, Guid? actorId)
    {
        ArgumentNullException.ThrowIfNull(readFrom);

        _inputs.Clear();
        _outputs.Clear();
        _providers.Clear();
        ReadFrom = readFrom.ToString();
        Digest = string.IsNullOrWhiteSpace(digest) ? "unknown" : digest.Trim();
        Message = string.IsNullOrWhiteSpace(message) ? "The module's interface could not be read." : message.Trim();
        State = SourceInterfaceState.Unreadable;
        Touch(actorId);
        RaiseDomainEvent(new SourceInterfaceUnreadableDomainEvent(Id, BlueprintVersionId, Level?.ToString(), Digest, Message));
    }

    /// <summary>
    /// Whether this reading describes the module <paramref name="source"/> names now: the same coordinate, and the
    /// digest it pins, when it pins one. A source changed since is another module, and nothing is imported from what
    /// was read of the last one.
    /// </summary>
    public bool Describes(BlueprintArtifactSource? source) =>
        source is not null
        && State is SourceInterfaceState.Read
        && string.Equals(ReadFrom, source.ToString(), StringComparison.Ordinal)
        && (source.Digest is null || string.Equals(source.Digest, Digest, StringComparison.OrdinalIgnoreCase));

    // ── Asks ──

    /// <summary>Asks for the level's module to be read again, whatever the last reading found.</summary>
    /// <remarks>
    /// It asks even while a reading is asked for or runs. The new ask makes the next inspect once the running one ends,
    /// so a source that changed during a reading is read again (ADR018).
    /// </remarks>
    public void RequestReading(Guid? actorId)
    {
        ReadRequestedAt = DateTimeOffset.UtcNow;
        Touch(actorId);
        RaiseDomainEvent(new SourceInterfaceReadRequestedDomainEvent(Id, BlueprintVersionId, Level?.ToString()));
    }

    /// <summary>
    /// Asks for this level's inputs, outputs or both to match what the module at <paramref name="source"/> declares,
    /// once it has been read. It asks for a reading too. An import already waiting for the same source adds the new
    /// parts.
    /// </summary>
    public void RequestImport(BlueprintArtifactSource source, bool inputs, bool outputs, Guid? actorId)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (!inputs && !outputs)
            throw new OrchestratorDomainException("An import brings inputs, outputs or both. Name which.");

        var forSource = source.ToString();
        var joining = IsImportPending && ImportForSource == forSource;

        ImportsInputs = inputs || (joining && ImportsInputs);
        ImportsOutputs = outputs || (joining && ImportsOutputs);
        ImportForSource = forSource;
        ImportRequestedAt = DateTimeOffset.UtcNow;
        ImportRequestedById = actorId;
        ReadRequestedAt = ImportRequestedAt;
        Touch(actorId);
        RaiseDomainEvent(new SourceInterfaceImportRequestedDomainEvent(
            Id, BlueprintVersionId, Level?.ToString(), forSource, ImportsInputs, ImportsOutputs));
    }

    /// <summary>
    /// Closes the asks that the inspect made at <paramref name="upTo"/> was for, once it ended, with or without an
    /// answer. An ask made since then stays open, and the next inspect is made from it.
    /// </summary>
    /// <remarks>
    /// So an open ask is always one that an answer can still come for. An ask the ended inspect could not answer is not
    /// asked again on its own. A person decides whether to ask again (ADR018).
    /// </remarks>
    public void CloseReadRequests(DateTimeOffset upTo)
    {
        var closed = CheckAsks.Close(ReadRequestedAt, upTo, open => ReadRequestedAt = open);

        if (CheckAsks.Close(ImportRequestedAt, upTo, open => ImportRequestedAt = open))
        {
            closed = true;
            ImportRequestedById = null;
            ImportForSource = null;
            ImportsInputs = false;
            ImportsOutputs = false;
        }

        if (!closed)
            return;

        Touch(null);
        RaiseDomainEvent(new SourceInterfaceReadRequestClosedDomainEvent(Id, BlueprintVersionId, Level?.ToString()));
    }

    public ObservedInput? FindInput(string name) => _inputs.FirstOrDefault(input => input.Name == name);

    public ObservedOutput? FindOutput(string name) => _outputs.FirstOrDefault(output => output.Name == name);
}
