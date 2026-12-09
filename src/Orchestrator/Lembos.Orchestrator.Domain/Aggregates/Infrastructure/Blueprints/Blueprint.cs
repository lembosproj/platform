using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// What an environment, a component or a resource is built from: a named blueprint with immutable versions. It
/// separates what to provision from how: an environment version picks a blueprint version for a declared need, and
/// the version knows which tool runs it.
/// </summary>
public abstract class Blueprint : PublishableEntity<Principal, Group, BlueprintVersion>, IAggregateRoot, IHasQualifiedName, IArchivable
{
    public QualifiedName Name { get; private set; } = null!;

    /// <remarks>The subclass already says it. It is stored so a query can filter a catalogue by it.</remarks>
    public BlueprintType Type { get; private set; }

    /// <summary>The tool type new levels are made with. It is never a fallback read when a level runs.</summary>
    public BlueprintToolType ToolType { get; private set; }

    public string? Description { get; private set; }
    public BlueprintStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == BlueprintStatus.Archived;
    public string? DeprecationReason { get; private set; }
    public string? ArchiveReason { get; private set; }

    // EF Core
    protected Blueprint() { }

    protected Blueprint(
        QualifiedName name,
        BlueprintToolType tool,
        BlueprintType type,
        Guid ownerId,
        string? description,
        Guid? createdById)
        : base(ownerId, createdById)
    {
        if (name is null)
            throw new OrchestratorDomainException("Blueprint name is required.");
        if (!Enum.IsDefined(tool))
            throw new OrchestratorDomainException($"Invalid tool '{tool}'.");
        if (!Enum.IsDefined(type))
            throw new OrchestratorDomainException($"Invalid blueprint type '{type}'.");

        Id = Guid.CreateVersion7();
        Name = name;
        ToolType = tool;
        Type = type;
        Description = description;
        Status = BlueprintStatus.Active;

        RaiseDomainEvent(new BlueprintCreatedDomainEvent(
            Id, name.ToString(), type.ToString(), tool.ToString()));
    }

    public static Blueprint For(
        BlueprintType type,
        QualifiedName name,
        BlueprintToolType tool,
        Guid ownerId,
        string? description,
        Guid? createdById) =>
        type switch
        {
            BlueprintType.Environment => new EnvironmentBlueprint(name, tool, ownerId, description, createdById),
            BlueprintType.Component => new ComponentBlueprint(name, tool, ownerId, description, createdById),
            BlueprintType.Resource => new ResourceBlueprint(name, tool, ownerId, description, createdById),
            _ => throw new OrchestratorDomainException($"Invalid blueprint type '{type}'.")
        };

    public EntityRef ToRef() => EntityRef.To(InfrastructureEntityTypes.Blueprint, Id);

    /// <summary>The newest published version a check could fetch: what an environment version resolves to.</summary>
    public BlueprintVersion? LatestRunnable => Versions
        .Where(version => version.IsRunnable)
        .OrderByDescending(version => version.PublishedAt)
        .ThenByDescending(version => version.Sequence)
        .FirstOrDefault();

    // ── Versions ──

    /// <summary>Starts a version as a draft: a tag, and the content of the version it copies, or nothing.</summary>
    /// <remarks>
    /// A copied source is checked again, because the answer recorded for the version it came from does not say whether
    /// the artifact is still there.
    /// </remarks>
    public BlueprintVersion DraftNewVersion(
        string versionTag,
        BlueprintVersion? copyFrom,
        string? description,
        Guid? createdByUserId)
    {
        if (copyFrom is not null && FindVersion(copyFrom.Id) is null)
            throw new OrchestratorDomainException($"Version '{copyFrom.VersionTag}' is not a version of '{Name}'.");

        var version = NewVersion(
            versionTag.Trim(), BlueprintTool.For(new ToolChoice(ToolType)), description, createdByUserId);

        if (copyFrom is not null)
            version.CopyContentFrom(copyFrom);

        AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);

        if (version.Tool.Source is not null)
            AskForCheck(version);

        return version;
    }

    /// <summary>
    /// Starts a draft with all its content at once, for code that assembles a version rather than section by section:
    /// the sample catalogue, a test. Each blueprint type offers it with what its type adds. <paramref name="compose"/>
    /// writes that before the inputs, which may depend on it.
    /// </summary>
    private protected TVersion DraftWhole<TVersion>(
        string versionTag,
        BlueprintArtifactSource source,
        BlueprintTool? tool,
        string? description,
        Guid? createdByUserId,
        IEnumerable<(EnvironmentLevel? Level, InputDeclaration Input)> inputs,
        IEnumerable<(EnvironmentLevel? Level, OutputDeclaration Output)> outputs,
        Action<TVersion> compose)
        where TVersion : BlueprintVersion
    {
        var version = (TVersion)NewVersion(
            versionTag.Trim(), tool ?? BlueprintTool.For(new ToolChoice(ToolType)), description,
            createdByUserId);
        version.ReplaceSource(source);
        compose(version);

        foreach (var (level, input) in inputs)
        {
            EnsureInputFits(level, input);
            version.AddInput(level, InputDefinition.From(input));
        }

        foreach (var (level, output) in outputs)
        {
            EnsureOutputFits(level, output);
            version.AddOutput(level, OutputDefinition.From(output));
        }

        AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
        AskForCheck(version);

        return version;
    }

    private protected abstract BlueprintVersion NewVersion(
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdByUserId);

    // ── A draft, section by section ──

    public BlueprintVersion RenameDraftVersion(Guid versionId, string versionTag, Guid? modifiedByUserId)
    {
        var version = RenameDraft(versionId, versionTag, modifiedByUserId);
        Amended(version);
        return version;
    }

    public BlueprintVersion UpdateDraftNotes(Guid versionId, string? description, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version =>
        {
            // Notes are not content — they describe a published version as well as a draft — but a draft's are
            // what this edits, and a published version's are left to its own history.
            if (version.Status != VersionStatus.Draft)
                throw new OrchestratorDomainException($"Version '{version.VersionTag}' is no longer a draft.");

            version.UpdateDescription(string.IsNullOrWhiteSpace(description) ? null : description.Trim());
        });

    /// <summary>
    /// Pins the tool that the draft's own artifact is applied with. A null choice unpins it: the blueprint's declared
    /// tool, at the version the platform runs by default. Where its state lives is kept.
    /// </summary>
    public BlueprintVersion UpdateDraftTool(
        Guid versionId,
        ToolChoice? choice,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.ApplyWith(choice, ToolType));

    public InputDefinition AddDraftInput(
        Guid versionId,
        EnvironmentLevel? level,
        InputDeclaration declaration,
        Guid? modifiedByUserId)
    {
        EnsureInputFits(level, declaration);

        InputDefinition? added = null;
        Amend(versionId, modifiedByUserId, version => added = version.AddInput(level, InputDefinition.From(declaration)));
        return added!;
    }

    /// <summary>Rewrites the input <paramref name="name"/> at <paramref name="level"/>, where it stays.</summary>
    public BlueprintVersion UpdateDraftInput(
        Guid versionId,
        EnvironmentLevel? level,
        string name,
        InputDeclaration declaration,
        Guid? modifiedByUserId)
    {
        EnsureInputFits(level, declaration);
        return Amend(versionId, modifiedByUserId,
            version => version.UpdateInput(level, name, InputDefinition.From(declaration)));
    }

    public BlueprintVersion RemoveDraftInputs(
        Guid versionId,
        EnvironmentLevel? level,
        IReadOnlyCollection<string> names,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.RemoveInputs(level, names));

    public OutputDefinition AddDraftOutput(
        Guid versionId,
        EnvironmentLevel? level,
        OutputDeclaration declaration,
        Guid? modifiedByUserId)
    {
        EnsureOutputFits(level, declaration);

        OutputDefinition? added = null;
        Amend(versionId, modifiedByUserId, version => added = version.AddOutput(level, Fitted(version, level, declaration)));
        return added!;
    }

    /// <summary>Rewrites the output <paramref name="name"/> at <paramref name="level"/>, where it stays.</summary>
    public BlueprintVersion UpdateDraftOutput(
        Guid versionId,
        EnvironmentLevel? level,
        string name,
        OutputDeclaration declaration,
        Guid? modifiedByUserId)
    {
        EnsureOutputFits(level, declaration);
        return Amend(versionId, modifiedByUserId,
            version => version.UpdateOutput(level, name, Fitted(version, level, declaration)));
    }

    public BlueprintVersion RemoveDraftOutput(Guid versionId, EnvironmentLevel? level, string name, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.RemoveOutput(level, name));

    // ── The providers a module needs (ADR011) ──

    /// <summary>
    /// Records what a check read one level of a draft's module to need. True when it changed what the draft held; a
    /// version no longer a draft records nothing, since its providers were frozen with it.
    /// </summary>
    /// <remarks>
    /// Not an author's change, so not under <see cref="Amend"/>: it is recorded whatever the blueprint's status.
    /// </remarks>
    public bool RecordDraftProviders(Guid versionId, EnvironmentLevel? level, ProviderReading reading, Guid? actorId)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var version = RequireVersion(versionId);

        if (version.Status != VersionStatus.Draft || !version.RecordProviders(level, reading))
            return false;

        Touch(actorId);
        RaiseDomainEvent(new BlueprintVersionProvidersReadDomainEvent(
            Id, version.Id, version.VersionTag, level.ToString(),
            reading is ProvidersRead read ? [.. read.Requirements.Select(requirement => requirement.ToString())] : [],
            (reading as ProvidersUnreadable)?.Reason));

        return true;
    }

    // ── A source, checked before it is saved (ADR018) ──

    /// <summary>
    /// Proposes a coordinate for a level and asks for it to be checked. The draft's source does not change
    /// until the check finds the artifact (<see cref="RecordDraftSourceCheck"/>).
    /// </summary>
    public BlueprintVersion ProposeDraftSource(
        Guid versionId,
        EnvironmentLevel? level,
        BlueprintArtifactSource source,
        Guid? modifiedByUserId)
    {
        EnsureLevelFits(level);
        EnsureAcceptingNewVersions();

        var version = RequireVersion(versionId);
        version.Propose(level, source);
        Touch(modifiedByUserId);

        RaiseDomainEvent(new BlueprintVersionCheckRequestedDomainEvent(Id, version.Id, version.VersionTag));
        return version;
    }

    /// <summary>
    /// Records what a check of a draft's candidate found, making it the source when the artifact was there.
    /// </summary>
    /// <remarks>
    /// Idempotent by state. An answer about a coordinate that is no longer the candidate (replaced, promoted, or the
    /// version was published) changes nothing, so a retried activity cannot record twice.
    /// </remarks>
    /// <returns>Whether the proposed source was found, and is now the level's own.</returns>
    public bool RecordDraftSourceCheck(
        Guid versionId,
        BlueprintArtifactSource checkedSource,
        BlueprintVersionAvailability status,
        string? message,
        string? resolvedDigest,
        DateTimeOffset checkedAt)
    {
        var version = RequireVersion(versionId);

        if (version.CandidateSource is null || !Equals(version.CandidateSource, checkedSource))
            return false;

        var promoted = version.RecordCandidateCheck(ToolType, checkedSource, status, message, resolvedDigest, checkedAt);
        Touch(null);

        if (!promoted)
            return false;

        Amended(version);

        // The other level's answer does not carry over a change to this one, so the whole version is checked again.
        if (version.AvailabilityStatus != BlueprintVersionAvailability.Available && version.Tool.Source is not null)
            AskForCheck(version);

        return true;
    }

    /// <summary>
    /// Makes a coordinate a level's source without waiting on a check — for when the source host is down, not
    /// for when the artifact is missing. Publishing still waits for a check that finds it.
    /// </summary>
    public BlueprintVersion SaveDraftSourceUnchecked(
        Guid versionId,
        EnvironmentLevel? level,
        BlueprintArtifactSource source,
        Guid? modifiedByUserId)
    {
        EnsureLevelFits(level);

        var version = Amend(versionId, modifiedByUserId, draft => draft.SaveSourceUnchecked(level, source, ToolType));

        if (version.Tool.Source is not null)
            AskForCheck(version);

        return version;
    }

    /// <summary>Removes a draft version outright, freeing its tag.</summary>
    /// <remarks>
    /// Drafts only, which <c>RemoveDraft</c> enforces. Withdrawing a draft instead would keep its tag reserved forever.
    /// </remarks>
    public void DiscardDraftVersion(Guid versionId, Guid? modifiedByUserId)
    {
        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException(
                $"Version '{versionId}' not found on blueprint '{Name}'.");

        var tag = version.VersionTag;

        RemoveDraft(versionId, modifiedByUserId);

        RaiseDomainEvent(new BlueprintVersionDiscardedDomainEvent(Id, versionId, tag));
    }

    public void RequestVersionCheck(Guid versionId, Guid? modifiedByUserId)
    {
        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException(
                $"Version '{versionId}' not found on blueprint '{Name}'.");

        Touch(modifiedByUserId);
        AskForCheck(version);
    }

    private void AskForCheck(BlueprintVersion version)
    {
        // Every ask follows the change that made it, which stamped who made it on the blueprint.
        version.AskForCheck(LastModifiedById ?? CreatedById);
        RaiseDomainEvent(new BlueprintVersionCheckRequestedDomainEvent(Id, version.Id, version.VersionTag));
    }

    /// <summary>
    /// Closes the asks of a version that a check made at <paramref name="upTo"/> was for, once it ended without
    /// answering them (<see cref="BlueprintVersion.CloseCheckRequests"/>). A version gone meanwhile has none to close.
    /// </summary>
    public void CloseVersionCheckRequests(Guid versionId, DateTimeOffset upTo)
    {
        if (FindVersion(versionId) is not { } version || !version.CloseCheckRequests(upTo))
            return;

        Touch(null);
        RaiseDomainEvent(new BlueprintVersionCheckRequestClosedDomainEvent(Id, version.Id, version.VersionTag));
    }

    /// <summary>
    /// Records a check's result against a version, and raises the availability event when its status changed. It goes
    /// through the root rather than the version, so the concurrency token changes and the event is raised.
    /// </summary>
    public void RecordVersionAvailability(
        Guid versionId,
        BlueprintVersionAvailability status,
        string? message,
        string? resolvedDigest,
        DateTimeOffset checkedAt,
        DateTimeOffset? askedUpTo = null,
        ArtifactFound? own = null,
        ArtifactFound? slot = null,
        Guid? checkId = null)
    {
        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException(
                $"Version '{versionId}' not found on blueprint '{Name}'.");

        var previousStatus = version.AvailabilityStatus;
        var previousLevels = (version.OwnArtifactAvailability, version.SlotArtifactAvailability);
        version.RecordAvailability(status, message, resolvedDigest, checkedAt, askedUpTo, own, slot);

        if (previousStatus == version.AvailabilityStatus)
        {
            if (previousLevels != (version.OwnArtifactAvailability, version.SlotArtifactAvailability))
                Touch(null);

            return;
        }

        Touch(null);
        RaiseDomainEvent(new BlueprintVersionAvailabilityChangedDomainEvent(
            Id, version.Id, version.VersionTag,
            previousStatus.ToString(), status.ToString(), message, checkId));
    }

    /// <summary>
    /// One change to a draft's content, under the guards every change shares. The blueprint must still take new
    /// versions, and the version's own setters refuse anything but a draft.
    /// </summary>
    private BlueprintVersion Amend(Guid versionId, Guid? modifiedByUserId, Action<BlueprintVersion> change) =>
        Amend<BlueprintVersion>(versionId, modifiedByUserId, change);

    /// <summary>The same, for what only this blueprint's type of version holds.</summary>
    private protected TVersion Amend<TVersion>(Guid versionId, Guid? modifiedByUserId, Action<TVersion> change)
        where TVersion : BlueprintVersion
    {
        // An archived blueprint is not on offer, so revising a version of it is work on something nobody
        // intends to build from.
        EnsureAcceptingNewVersions();

        var version = (TVersion)RequireVersion(versionId);
        change(version);
        Touch(modifiedByUserId);
        Amended(version);
        return version;
    }

    private void Amended(BlueprintVersion version) =>
        RaiseDomainEvent(new BlueprintVersionAmendedDomainEvent(Id, version.Id, version.VersionTag, version.ContentHash));

    /// <summary>
    /// Checks that every side named on an input's paths answers a blueprint of this type. Only an environment
    /// blueprint's inputs may be left to the environment (ADR014).
    /// </summary>
    private void EnsureProvidersFit(string name, IEnumerable<InputBinding> bindings) =>
        Refuse(ProviderProblems(name, bindings));

    private protected virtual IEnumerable<string> ProviderProblems(string name, IEnumerable<InputBinding> bindings)
    {
        foreach (var binding in bindings)
        {
            var at = binding.Path.Length == 0 ? $"'{name.Trim()}'" : $"'{name.Trim()}.{binding.Path}'";

            if (binding.Provider == InputProvider.Environment)
            {
                yield return $"{at} cannot be left to the environment: '{Name}' is {Article.Before(Type)} blueprint, and nothing "
                             + "answers its inputs on an environment's behalf. Read what differs per environment from "
                             + "environment.outputs.*, environment.slot.dimensions.* or the context, or leave it to the spec.";
            }
        }
    }

    /// <summary>The write-time form of a check: the first problem it finds, refused.</summary>
    private protected static void Refuse(IEnumerable<string> problems)
    {
        if (problems.FirstOrDefault() is { } problem)
            throw new OrchestratorDomainException(problem);
    }

    private void EnsureInputFits(EnvironmentLevel? level, InputDeclaration declaration)
    {
        EnsureLevelFits(level);
        EnsureProvidersFit(declaration.Name, declaration.Bindings ?? []);
        EnsureVocabularyFits(declaration.Name, level, declaration.Bindings ?? []);
    }

    /// <summary>
    /// Checks that every name an input's answer reads is one that an input of this blueprint may read at its level
    /// (<see cref="ValueVocabulary.For"/>). The editor offers the same names.
    /// </summary>
    private void EnsureVocabularyFits(string name, EnvironmentLevel? level, IEnumerable<InputBinding> bindings) =>
        Refuse(VocabularyProblems(name, level, bindings));

    private IEnumerable<string> VocabularyProblems(string name, EnvironmentLevel? level, IEnumerable<InputBinding> bindings)
    {
        foreach (var binding in bindings)
        {
            var at = binding.Path.Length == 0 ? name.Trim() : $"{name.Trim()}.{binding.Path}";

            if (binding.Expression is DerivationExpression { Name: var derived }
                && !ValueVocabulary.OffersDerivation(Type, level, derived))
                yield return $"'{at}' takes derived:{derived}, which an input of {Article.Before(Type)} blueprint does not have.";

            var reads = binding.Expression?.Reads ?? [];

            if (reads.FirstOrDefault(reference => !ValueVocabulary.Offers(Type, level, reference)) is { } refused)
            {
                var where = Where(level);

                yield return refused is EnvironmentOutputReference
                    ? $"'{at}' reads {refused}, and {where} publishes the environment's outputs rather than reading "
                      + "them. Only its slot level, and what runs on the environment, reads them."
                    : ValueVocabulary.SlotDimensionKey(refused) is { } dimension
                        ? $"'{at}' reads {refused}, and {where} is shared by every slot it serves. A dimension "
                          + $"reaches it by name instead: leave '{dimension}' to the environment, and each slot's "
                          + "dimension answers it."
                        : $"'{at}' reads {refused}, which {where} cannot read: it resolves to nothing wherever it is built.";
            }
        }
    }

    /// <summary>What reads at <paramref name="level"/>, as a refusal names it.</summary>
    private protected virtual string Where(EnvironmentLevel? level) => $"{Article.Before(Type)} blueprint";

    /// <summary>
    /// A level whose module was read to reach no target, and whose state the platform keeps, runs under no target. A
    /// <c>target.*</c> it reads would resolve to nothing at every instance.
    /// </summary>
    private static IEnumerable<string> TargetProblems(string name, BlueprintTool level, IEnumerable<InputBinding> bindings)
    {
        if (level is not ModuleTool { RunsUnder: null, Providers: ProvidersRead })
            yield break;

        foreach (var binding in bindings)
        {
            if ((binding.Expression?.Reads ?? []).FirstOrDefault(reference =>
                    reference is ContextReference { Name: var named } && named.StartsWith("target.", StringComparison.Ordinal))
                is { } read)
            {
                var at = binding.Path.Length == 0 ? name.Trim() : $"{name.Trim()}.{binding.Path}";

                yield return $"'{at}' reads {read}, and its module reaches no target and keeps its state with the platform, "
                             + "so its work has no target to say.";
            }
        }
    }

    private void EnsureOutputFits(EnvironmentLevel? level, OutputDeclaration declaration)
    {
        EnsureLevelFits(level);
        Refuse(OutputProblems(declaration.Name.Trim(), declaration.Source));
    }

    /// <summary>
    /// The output a declaration comes to, refused where its source does not fit the level's current tool. It is checked
    /// again at publish, because a draft may still change its tool.
    /// </summary>
    private static OutputDefinition Fitted(BlueprintVersion version, EnvironmentLevel? level, OutputDeclaration declaration)
    {
        var output = OutputDefinition.From(declaration);

        if (version.ToolAt(level) is { } tool && ToolProblem(output, tool.Type) is { } problem)
            throw new OrchestratorDomainException(problem);

        return output;
    }

    /// <summary>Only an environment blueprint promises outputs each environment version declares.</summary>
    private protected virtual IEnumerable<string> OutputProblems(string name, OutputSource? source)
    {
        if (source is DeclaredOutput)
        {
            yield return $"'{name}' is declared by each environment version, and '{Name}' is a "
                         + $"{Type} blueprint, which no environment version answers for. Only an environment blueprint "
                         + "declares one.";
        }
    }

    private protected virtual void EnsureLevelFits(EnvironmentLevel? level)
    {
        if (level is not null)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' is {Article.Before(Type)} blueprint, built as one where it is placed, so nothing of it is at the "
                + $"{(level == EnvironmentLevel.Slot ? "slot level" : "foundation")}. Only an environment blueprint has a foundation "
                + "and builds something at each slot.");
        }
    }

    private protected virtual IReadOnlyList<EnvironmentLevel?> Levels => [null];

    // ── Mutations ──

    public void Rename(QualifiedName newName, Guid? modifiedByUserId)
    {
        if (newName is null)
            throw new OrchestratorDomainException("Blueprint name is required.");
        if (Name == newName)
            return;

        var oldName = Name;
        Name = newName;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new BlueprintRenamedDomainEvent(Id, oldName.ToString(), newName.ToString()));
    }

    public void UpdateDescription(string? description, Guid? modifiedByUserId)
    {
        if (Description == description)
            return;

        Description = description;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new BlueprintDescriptionChangedDomainEvent(Id, Name.ToString()));
    }

    /// <summary>Changes the tool type for new levels; a level already made keeps the tool it records.</summary>
    public void ChangeToolType(BlueprintToolType tool, Guid? modifiedByUserId)
    {
        if (!Enum.IsDefined(tool))
            throw new OrchestratorDomainException($"Invalid tool '{tool}'.");
        if (ToolType == tool)
            return;

        var oldTool = ToolType;
        ToolType = tool;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new BlueprintToolTypeChangedDomainEvent(Id, Name.ToString(), oldTool.ToString(), tool.ToString()));
    }

    public void Deprecate(string reason, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A reason is required to deprecate a blueprint.");
        if (Status == BlueprintStatus.Deprecated)
            throw new OrchestratorDomainException($"Blueprint '{Name}' is already deprecated.");
        if (Status == BlueprintStatus.Archived)
            throw new OrchestratorDomainException($"Blueprint '{Name}' is archived and cannot be deprecated.");

        Status = BlueprintStatus.Deprecated;
        DeprecationReason = reason;

        // Existing pins keep resolving — a deprecated version stays resolvable — but nothing
        // new should choose any version of a deprecated blueprint.
        DeprecateAllPublishedVersions(reason);

        Touch(modifiedByUserId);
        RaiseDomainEvent(new BlueprintDeprecatedDomainEvent(Id, Name.ToString(), reason));
    }

    public void Archive(string reason, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A reason is required to archive a blueprint.");
        if (Status == BlueprintStatus.Archived)
            throw new OrchestratorDomainException($"Blueprint '{Name}' is already archived.");

        Status = BlueprintStatus.Archived;
        ArchiveReason = reason;

        if (Status != BlueprintStatus.Deprecated)
            DeprecateAllPublishedVersions(reason);

        Touch(modifiedByUserId);
        RaiseDomainEvent(new BlueprintArchivedDomainEvent(Id, Name.ToString(), reason));
    }

    public void Restore(Guid? modifiedByUserId)
    {
        if (Status == BlueprintStatus.Active)
            throw new OrchestratorDomainException($"Blueprint '{Name}' is already active.");

        Status = BlueprintStatus.Active;
        DeprecationReason = null;
        ArchiveReason = null;
        Touch(modifiedByUserId);

        // Versions are deliberately left deprecated. Restoring the blueprint says it may be
        // used again; it does not assert that every version deprecated along the way is
        // trustworthy. Reactivating those is a per-version decision.
        RaiseDomainEvent(new BlueprintRestoredDomainEvent(Id, Name.ToString()));
    }

    // ── Versioning hooks ──

    protected override void OnVersionPublished(BlueprintVersion version)
    {
        RaiseDomainEvent(new BlueprintVersionPublishedDomainEvent(
            Id, version.Id, version.VersionTag, version.Tool.Source!.ToString()));

        // A version applied with the other module tool moves the blueprint to it: Terraform and OpenTofu run the same
        // module, so the tool its versions are now published with is the one it declares — what a new draft starts with
        // and what the list shows and filters by. A chart and a module never swap here; that is ChangeToolType's.
        if (version.Tool.Type != ToolType && version.Tool.Type.IsModuleTool() && ToolType.IsModuleTool())
        {
            var oldTool = ToolType;
            ToolType = version.Tool.Type;
            RaiseDomainEvent(new BlueprintToolTypeChangedDomainEvent(Id, Name.ToString(), oldTool.ToString(), ToolType.ToString()));
        }
    }

    protected override void OnVersionStatusChanged(
        BlueprintVersion version,
        VersionStatus previousStatus) =>
        RaiseDomainEvent(new BlueprintVersionStatusChangedDomainEvent(
            Id, version.Id, version.VersionTag,
            previousStatus.ToString(), version.Status.ToString(), version.StatusReason));

    protected override void EnsureAcceptingNewVersions()
    {
        if (Status == BlueprintStatus.Archived)
            throw new OrchestratorDomainException(
                $"Cannot publish a new version for archived blueprint '{Name}'.");
    }

    /// <summary>Refuses a version that is not whole yet: whatever its readiness withholds.</summary>
    protected override void EnsureVersionPublishable(BlueprintVersion version) =>
        ReadinessOf(version).EnsurePublishable(Describe(version));

    /// <summary>A version as a refusal names it.</summary>
    public string Describe(BlueprintVersion version) => $"Version '{version.VersionTag}' of blueprint '{Name}'";

    // ── Readiness ──

    /// <summary>
    /// The status of each section of a draft: what publishing is refused for, and what its version page shows before
    /// anyone presses Publish (ADR017).
    /// </summary>
    /// <remarks>
    /// Rows are checked again here: a draft copied from an older version may predate a rule, and some rules depend on
    /// several rows or on the tool (ADR014). The caller adds checks that need other blueprints
    /// (<see cref="DraftReadiness.With"/>).
    /// </remarks>
    public DraftReadiness ReadinessOf(BlueprintVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        List<ReadinessItem> items = [ArtifactReadiness(version)];

        // The version's own artifact is read before its levels; a slot level exists only with a source of its own.
        foreach (var level in Levels)
        {
            if (version.ToolAt(level) is { } applied)
                AddLevel(items, version, level, applied);
        }

        items.AddRange(ReadinessOfTypeContent(version));

        return new DraftReadiness(items);
    }

    /// <summary>The status of what only this type of version holds, listed after its levels.</summary>
    private protected virtual IEnumerable<ReadinessItem> ReadinessOfTypeContent(BlueprintVersion version) => [];

    /// <summary>
    /// Whether the platform has found the version's artifact (ADR018). A check that has not answered is pending, never
    /// blocked, because an unchecked source is not known to be wrong.
    /// </summary>
    private static ReadinessItem ArtifactReadiness(BlueprintVersion version)
    {
        const string section = BlueprintSections.Artifact;

        // Publishing freezes the content, and a candidate still being fetched would be dropped by it unseen.
        if (version.IsCandidateCheckPending)
            return new ReadinessItem(section, ReadinessStatus.Pending, "A proposed source is still being checked. Publish once its check has answered.");

        if (version.Tool.Source is not { } source)
            return new ReadinessItem(section, ReadinessStatus.Blocked, "No source yet. Save one, and its check, first.");

        if (version.IsCheckPending && version.AvailabilityStatus != BlueprintVersionAvailability.Available)
            return new ReadinessItem(section, ReadinessStatus.Pending, "Its artifact is still being checked. It can be published once the check finds it.");

        if (version.HasDigestMismatch)
        {
            return new ReadinessItem(section, ReadinessStatus.Blocked,
                $"It pins digest {source.Digest}, but its reference now resolves to {version.ResolvedDigest}. Pin the "
                + "digest it resolves to, or point it at the one it pinned.");
        }

        return version.AvailabilityStatus switch
        {
            BlueprintVersionAvailability.Available => new ReadinessItem(section, ReadinessStatus.Ready, "Found by the platform."),

            BlueprintVersionAvailability.Unknown => new ReadinessItem(section, ReadinessStatus.Blocked,
                "Not checked yet. It can be published once a check finds its artifact."),

            _ => new ReadinessItem(section, ReadinessStatus.Blocked,
                $"The last check of its artifact found it {version.AvailabilityStatus}"
                + (version.AvailabilityMessage is { Length: > 0 } message ? $" — {message}" : ".")
                + (version.AvailabilityStatus == BlueprintVersionAvailability.Unauthorized
                    ? " A credential that opens its repository lets the platform fetch it."
                    : string.Empty))
        };
    }

    private void AddLevel(List<ReadinessItem> items, BlueprintVersion version, EnvironmentLevel? level, BlueprintTool applied)
    {
        var slot = level == EnvironmentLevel.Slot;
        var tool = applied.Type;
        var applying = slot ? BlueprintSections.SlotApplying : BlueprintSections.Applying;

        items.Add(applied switch
        {
            // Only the blueprint knows what it builds: taking the level down would take the record of what it built with
            // it, and nothing would say what stands.
            ModuleTool { State: KubernetesState { Key: var key } } when key == TargetKey.Cluster
                                                                                 && BuildsCluster(version)
                => new ReadinessItem(applying, ReadinessStatus.Blocked,
                    $"Keeps its state in the {key} this blueprint builds, so taking it down would take the record of "
                    + "what it built with it. Keep it with the platform, or in a cluster registered beside it."),
            { IsPinned: false } => new ReadinessItem(applying, ReadinessStatus.Caution,
                $"No {tool} version pinned: applied with the one the platform runs by default."),
            _ => new ReadinessItem(applying, ReadinessStatus.Ready, applied.Applied)
        });

        var inputsSection = slot ? BlueprintSections.SlotInputs : BlueprintSections.Inputs;
        var inputs = version.InputsAt(level).ToList();

        items.Add(new ReadinessItem(inputsSection, ReadinessStatus.Ready, Counted(inputs.Count, "Takes nothing.", "input")
                                                                         + InputsNote(inputs)));

        foreach (var input in inputs)
        {
            items.AddRange(Blocked(inputsSection,
                [
                    .. ProviderProblems(input.Name, input.Bindings), .. VocabularyProblems(input.Name, level, input.Bindings),
                    .. TargetProblems(input.Name, applied, input.Bindings)
                ]));
        }

        var outputsSection = slot ? BlueprintSections.SlotOutputs : BlueprintSections.Outputs;
        var outputs = version.OutputsAt(level).ToList();

        items.Add(new ReadinessItem(outputsSection, ReadinessStatus.Ready, Counted(outputs.Count, "Returns nothing.", "output")));
        items.AddRange(Blocked(outputsSection, outputs.SelectMany(output => OutputProblems(output.Name, output.Source))));

        items.AddRange(Blocked(outputsSection, ToolProblems(outputs, tool)));

        // A chart reaches its cluster alone; only a module names providers of its own.
        if (tool.IsModuleTool())
            items.AddRange(ProviderReadiness(version, level));
    }

    /// <summary>
    /// What a module level's module needs of providers, as a check last read it: a refusal for each the platform
    /// cannot configure from any target it reaches (ADR011).
    /// </summary>
    /// <remarks>
    /// A module never read, or unreadable, is a caution rather than a refusal: what it needs then shows at its first
    /// tool step.
    /// </remarks>
    private static IEnumerable<ReadinessItem> ProviderReadiness(BlueprintVersion version, EnvironmentLevel? level)
    {
        var section = level == EnvironmentLevel.Slot ? BlueprintSections.SlotProviders : BlueprintSections.Providers;

        if (version.ProvidersAt(level) is not { } reading)
        {
            yield return new ReadinessItem(section, ReadinessStatus.Caution,
                "Not read yet. The next check of its artifact reads what its module needs.");
            yield break;
        }

        if (!reading.Describes(version.ToolAt(level)?.Source))
        {
            yield return new ReadinessItem(section, ReadinessStatus.Pending,
                "Read from a source it no longer names. The check of its source reads them again.");
            yield break;
        }

        if (reading is ProvidersUnreadable { Reason: var why })
        {
            yield return new ReadinessItem(section, ReadinessStatus.Caution, $"Its module could not be read: {why}");
            yield break;
        }

        var read = (ProvidersRead)reading;

        yield return new ReadinessItem(section, ReadinessStatus.Ready, read.Requirements.Count == 0
            ? "Needs no provider."
            : $"Needs {string.Join(", ", read.Requirements)}.");

        foreach (var unsupported in read.Requirements.OfType<UnsupportedProviderRequirement>())
        {
            yield return new ReadinessItem(section, ReadinessStatus.Blocked,
                $"'{unsupported}' is {unsupported.Source}, which nothing the platform reaches configures. It configures "
                + $"{TerraformProviderSources.ConfiguredSources}, and providers that need no credential.");
        }

        // A caution, since a module may tag nothing that matters, and a refusal would hold every module written before
        // the marks were offered. Without it, nothing in Azure said which instance made a resource (finding 59 of the
        // AKS install test of 1.0.0).
        if (read.Requirements.FirstOrDefault(requirement => TerraformProviderSources.MarksOnlyThroughTheModule(requirement.Source))
                is { } untagged
            && !version.ReadsInstanceMarksAt(level))
        {
            yield return new ReadinessItem(section, ReadinessStatus.Caution,
                $"What it makes with '{untagged}' will not carry the instance's marks: {untagged.Source} has no tags for "
                + $"every resource. Read {BlueprintVersion.InstanceMarks} in the input its module merges into each "
                + "resource's tags.");
        }
    }

    /// <summary>Whether a version of this blueprint builds the cluster a level's state would be kept in.</summary>
    private protected virtual bool BuildsCluster(BlueprintVersion version) => false;

    /// <summary>What a level's inputs put on others, after their count; nothing unless a spec answers them.</summary>
    private protected virtual string InputsNote(IReadOnlyList<InputDefinition> inputs) => string.Empty;

    private static string Counted(int count, string none, string noun) => count switch
    {
        0 => none,
        1 => $"1 {noun}.",
        _ => $"{count} {noun}s."
    };

    private protected static IEnumerable<ReadinessItem> Blocked(string section, IEnumerable<string> problems) =>
        problems.Select(problem => new ReadinessItem(section, ReadinessStatus.Blocked, problem));

    private static IEnumerable<string> ToolProblems(IEnumerable<OutputDefinition> outputs, BlueprintToolType tool) =>
        outputs.Select(output => ToolProblem(output, tool)).OfType<string>();

    /// <summary>
    /// Helm publishes nothing a consumer could read, so every output a Helm level declares is read after the apply. A
    /// tool with outputs of its own reads none, because a reading would be a second answer to one question. An output
    /// that each environment version declares is neither, and fits both.
    /// </summary>
    private static string? ToolProblem(OutputDefinition output, BlueprintToolType tool) => (tool, output.Source) switch
    {
        (_, DeclaredOutput) => null,
        (BlueprintToolType.Helm, OwnOutput) =>
            $"'{output.Name}' says nowhere it is read from. Helm produces no outputs of its own, "
            + "so read it from values.*, release.*, or the context an input reads.",
        (not BlueprintToolType.Helm, { IsReadAfterApply: true }) =>
            $"'{output.Name}' is read after the apply, and {tool} publishes its outputs itself.",
        _ => null
    };

    protected override string DescribeSelf() => Name.ToString();
}
