using Lembos.Core;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;

/// <summary>Whether a webhook may be sent its events yet.</summary>
public enum WebhookConnection
{
    /// <summary>Waiting for its endpoint to answer the test event.</summary>
    Pending = 1,

    Connected = 2
}

/// <summary>
/// A group's endpoint, sent the events it subscribes to from the platform's catalog, each signed with a key of its own
/// (ADR020).
/// </summary>
/// <remarks>
/// Nothing is sent to it until its endpoint has answered a signed test event, so a mistyped address is found while
/// somebody is looking at it, not by events that go nowhere. Its narrowing is kept here rather than as a webhook per
/// environment or component: a team with one endpoint keeps one webhook, and one that is not narrowed hears of what the
/// team adds later.
/// </remarks>
public class Webhook : OwnedEntity<Principal, Group>, IAggregateRoot
{
    public const int NameMaxLength = 100;
    public const int UrlMaxLength = 2048;
    public const int ConnectionMessageMaxLength = 500;

    /// <summary>How many environments, and how many components and resources, a webhook may be narrowed to.</summary>
    public const int NarrowedToMaxCount = 50;

    public string Name { get; private set; } = null!;

    /// <summary>Where its events are posted: HTTPS, or plain HTTP to a receiver on the developer's machine.</summary>
    public string Url { get; private set; } = null!;

    /// <summary>The signing-key credential its requests are signed with.</summary>
    public Guid SigningKeyId { get; private set; }

    private readonly List<string> _eventTypes = [];

    /// <summary>The catalog's types it is sent, in the catalog's order.</summary>
    public IReadOnlyList<string> EventTypes => _eventTypes.AsReadOnly();

    /// <summary>Whether what the group's subgroups own reaches it too.</summary>
    public bool IncludeSubgroups { get; private set; }

    private readonly List<Guid> _environmentIds = [];

    /// <summary>The environments its workflow and instance events are narrowed to; empty for all.</summary>
    public IReadOnlyList<Guid> EnvironmentIds => _environmentIds.AsReadOnly();

    private readonly List<EntityRef> _subjectIds = [];

    /// <summary>
    /// The components and resources its workflow and instance events are narrowed to, each with its type; empty for
    /// everything its group owns.
    /// </summary>
    public IReadOnlyList<EntityRef> SubjectIds => _subjectIds.AsReadOnly();

    public bool IsPaused { get; private set; }

    public WebhookConnection Connection { get; private set; }

    public DateTimeOffset? ConnectedAt { get; private set; }

    /// <summary>Why the last test event was not accepted, in words a person can act on; null once one is.</summary>
    public string? ConnectionMessage { get; private set; }

    public DateTimeOffset? LastDeliveredAt { get; private set; }

    public bool IsConnected => Connection == WebhookConnection.Connected;

    // EF Core
    protected Webhook() { }

    public Webhook(
        Guid groupId,
        string name,
        string url,
        Guid signingKeyId,
        IEnumerable<string> eventTypes,
        bool includeSubgroups,
        IEnumerable<Guid>? environmentIds,
        IEnumerable<EntityRef>? subjectIds,
        Guid? createdById)
        : base(groupId, createdById)
    {
        if (signingKeyId == Guid.Empty)
            throw new OrchestratorDomainException("A webhook is signed with a key of its own.");

        Name = NormalizeName(name);
        Url = NormalizeUrl(url);
        SigningKeyId = signingKeyId;
        IncludeSubgroups = includeSubgroups;
        Connection = WebhookConnection.Pending;
        _eventTypes.AddRange(Ordered(eventTypes));
        _environmentIds.AddRange(Environments(environmentIds));
        _subjectIds.AddRange(Subjects(subjectIds));

        RaiseDomainEvent(new WebhookAddedDomainEvent(Id, groupId, Name, Url, EventTypes, [.. _environmentIds], SubjectNames()));
        RaiseDomainEvent(new WebhookVerificationRequestedDomainEvent(Id, Url));
    }

    public EntityRef ToRef() => EntityRef.To(AutomationEntityTypes.Webhook, Id);

    /// <summary>
    /// Whether an event of <paramref name="eventType"/>, in <paramref name="environmentId"/> and about
    /// <paramref name="subjects"/>, is sent here now (ADR020).
    /// </summary>
    /// <param name="environmentId">The environment it happened in; null where it has none.</param>
    /// <param name="subjects">The components and resources it is about, as a release's items; none for a check.</param>
    public bool Wants(string eventType, Guid? environmentId, IReadOnlyCollection<EntityRef> subjects) =>
        IsConnected && !IsPaused && _eventTypes.Contains(eventType)
        && (!WebhookEventTypes.IsNarrowable(eventType) || Admits(environmentId, subjects));

    /// <summary>
    /// Whether events about <paramref name="entity"/> reach it, where the entity is an environment, a component or a
    /// resource. The entity's page lists the webhooks for which this is true (ADR020).
    /// </summary>
    /// <remarks>
    /// Whether it is connected or paused is left out: the page says who hears of the entity, not who listens this
    /// minute.
    /// </remarks>
    public bool HearsOf(EntityRef entity) =>
        _eventTypes.Any(WebhookEventTypes.IsNarrowable)
        && entity.Type switch
        {
            DeliveryEntityTypes.Environment => Admits(entity.Id, []),
            CatalogEntityTypes.Component or CatalogEntityTypes.Resource =>
                Admits(_environmentIds.Count > 0 ? _environmentIds[0] : null, [entity]),
            _ => false
        };

    public void Update(
        string name,
        string url,
        IEnumerable<string> eventTypes,
        bool includeSubgroups,
        IEnumerable<Guid>? environmentIds,
        IEnumerable<EntityRef>? subjectIds,
        Guid? modifiedById)
    {
        var newName = NormalizeName(name);
        var newUrl = NormalizeUrl(url);
        var newTypes = Ordered(eventTypes);
        var newEnvironments = Environments(environmentIds);
        var newSubjects = Subjects(subjectIds);
        var changed = false;

        if (newName != Name)
        {
            var oldName = Name;
            Name = newName;
            changed = true;
            RaiseDomainEvent(new WebhookRenamedDomainEvent(Id, oldName, newName));
        }

        if (!newTypes.SequenceEqual(_eventTypes))
        {
            _eventTypes.Clear();
            _eventTypes.AddRange(newTypes);
            changed = true;
            RaiseDomainEvent(new WebhookEventTypesChangedDomainEvent(Id, EventTypes));
        }

        if (includeSubgroups != IncludeSubgroups)
        {
            IncludeSubgroups = includeSubgroups;
            changed = true;
            RaiseDomainEvent(new WebhookSubgroupsChangedDomainEvent(Id, includeSubgroups));
        }

        if (!newEnvironments.ToHashSet().SetEquals(_environmentIds) || !newSubjects.ToHashSet().SetEquals(_subjectIds))
        {
            _environmentIds.Clear();
            _environmentIds.AddRange(newEnvironments);
            _subjectIds.Clear();
            _subjectIds.AddRange(newSubjects);
            changed = true;
            RaiseDomainEvent(new WebhookNarrowingChangedDomainEvent(Id, [.. _environmentIds], SubjectNames()));
        }

        if (newUrl != Url)
        {
            var oldUrl = Url;
            Url = newUrl;
            Connection = WebhookConnection.Pending;
            ConnectedAt = null;
            ConnectionMessage = null;
            changed = true;
            RaiseDomainEvent(new WebhookUrlChangedDomainEvent(Id, oldUrl, newUrl));
            RaiseDomainEvent(new WebhookVerificationRequestedDomainEvent(Id, newUrl));
        }

        if (changed)
            Touch(modifiedById);
    }

    public void Pause(Guid? modifiedById) => SetPaused(true, modifiedById);

    public void Resume(Guid? modifiedById) => SetPaused(false, modifiedById);

    /// <summary>Asks for a test event, to connect a waiting one or check that a connected one still answers.</summary>
    public void RequestVerification(Guid? modifiedById)
    {
        Touch(modifiedById);
        RaiseDomainEvent(new WebhookVerificationRequestedDomainEvent(Id, Url));
    }

    /// <summary>
    /// Records that <paramref name="url"/> accepted its test event, which connects a webhook still waiting for it.
    /// </summary>
    /// <remarks>
    /// An answer from an address it no longer posts to is dropped. This is an observation rather than an edit, so it
    /// leaves the version a person is editing alone.
    /// </remarks>
    public void ConnectByAnswer(string url, DateTimeOffset at)
    {
        if (url != Url || (IsConnected && ConnectionMessage is null))
            return;

        Connection = WebhookConnection.Connected;
        ConnectedAt ??= at;
        ConnectionMessage = null;

        RaiseDomainEvent(new WebhookVerifiedDomainEvent(Id, Url));
    }

    /// <summary>
    /// Records why <paramref name="url"/> did not accept its test event. One still waiting goes on waiting; one
    /// connected stays connected, since a test that failed once says less than the deliveries that keep arriving.
    /// </summary>
    public void RecordVerificationFailure(string url, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("Why the test event was not accepted is needed.");
        if (url != Url)
            return;

        var said = reason.Trim() is var trimmed && trimmed.Length > ConnectionMessageMaxLength
            ? trimmed[..(ConnectionMessageMaxLength - 1)] + "…"
            : trimmed;

        if (ConnectionMessage == said)
            return;

        ConnectionMessage = said;
        RaiseDomainEvent(new WebhookVerificationFailedDomainEvent(Id, Url, said));
    }

    /// <summary>Records that an event reached it, for its row to say when one last did.</summary>
    public void RecordDelivered(DateTimeOffset at)
    {
        if (LastDeliveredAt >= at)
            return;

        LastDeliveredAt = at;
        RaiseDomainEvent(new WebhookDeliveredDomainEvent(Id, at));
    }

    /// <summary>Records that it is going. The caller removes the row, its deliveries and its signing key.</summary>
    public void Remove(Guid? removedById)
    {
        Touch(removedById);
        RaiseDomainEvent(new WebhookRemovedDomainEvent(Id, OwnerId, Name, Url));
    }

    private void SetPaused(bool paused, Guid? modifiedById)
    {
        if (IsPaused == paused)
            return;

        IsPaused = paused;
        Touch(modifiedById);
        RaiseDomainEvent(new WebhookPausedDomainEvent(Id, paused));
    }

    private static string NormalizeName(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;

        return trimmed.Length is > 0 and <= NameMaxLength
            ? trimmed
            : throw new OrchestratorDomainException($"A webhook's name is 1 to {NameMaxLength} characters.");
    }

    /// <summary>The URL as it is kept, or why a webhook may not post to it (ADR020).</summary>
    public static string NormalizeUrl(string url)
    {
        var trimmed = url?.Trim() ?? string.Empty;

        if (trimmed.Length is 0 or > UrlMaxLength)
            throw new OrchestratorDomainException($"A webhook's URL is 1 to {UrlMaxLength} characters.");

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new OrchestratorDomainException($"'{trimmed}' is not a web address. A webhook's URL starts with https://.");

        // The signing key is what proves a request is the platform's; a login in the address would be a second secret,
        // kept in plain sight on every page that shows the webhook.
        if (uri.UserInfo.Length > 0)
            throw new OrchestratorDomainException("A webhook's URL carries no user name or password: its signing key proves who sent it.");

        if (uri.Scheme == "http" && !IsLocal(uri.Host))
        {
            throw new OrchestratorDomainException(
                $"'{trimmed}' is not HTTPS. Plain HTTP is sent only to a receiver on this machine: localhost, or a name "
                + "under .localhost.");
        }

        return uri.AbsoluteUri;
    }

    /// <summary>
    /// Whether its narrowing lets an event through: on each dimension it narrows, the event names one of its picks.
    /// </summary>
    private bool Admits(Guid? environmentId, IReadOnlyCollection<EntityRef> subjects) =>
        (_environmentIds.Count == 0 || (environmentId is { } environment && _environmentIds.Contains(environment)))
        && (_subjectIds.Count == 0 || subjects.Any(_subjectIds.Contains));

    /// <summary>Its subjects as its events record them: <c>component:…</c>, <c>resource:…</c>.</summary>
    private IReadOnlyList<string> SubjectNames() => [.. _subjectIds.Select(subject => subject.ToString())];

    private static List<Guid> Environments(IEnumerable<Guid>? environmentIds)
    {
        var picked = environmentIds?.Distinct().ToList() ?? [];

        if (picked.Contains(Guid.Empty))
            throw new OrchestratorDomainException("An environment a webhook is narrowed to is named by its id.");
        if (picked.Count > NarrowedToMaxCount)
            throw new OrchestratorDomainException($"A webhook is narrowed to at most {NarrowedToMaxCount} environments.");

        return picked;
    }

    private static List<EntityRef> Subjects(IEnumerable<EntityRef>? subjectIds)
    {
        var picked = subjectIds?.Distinct().ToList() ?? [];

        if (picked.FirstOrDefault(subject => subject.Type is not (CatalogEntityTypes.Component or CatalogEntityTypes.Resource))
            is { } other)
        {
            throw new OrchestratorDomainException($"A webhook is narrowed to components and resources, not to {Article.Before(other.Type)}.");
        }

        if (picked.Count > NarrowedToMaxCount)
            throw new OrchestratorDomainException($"A webhook is narrowed to at most {NarrowedToMaxCount} components and resources.");

        return picked;
    }

    private static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>The types asked for, each one the catalog publishes, in the catalog's order.</summary>
    private static List<string> Ordered(IEnumerable<string> eventTypes)
    {
        var wanted = eventTypes?.ToHashSet(StringComparer.Ordinal) ?? [];

        if (wanted.FirstOrDefault(type => !WebhookEventTypes.IsSubscribable(type)) is { } unknown)
            throw new OrchestratorDomainException($"'{unknown}' is not an event type the platform publishes.");
        if (wanted.Count == 0)
            throw new OrchestratorDomainException("A webhook is sent at least one type of event.");

        return [.. WebhookEventTypes.Subscribable.Select(type => type.Name).Where(wanted.Contains)];
    }
}
