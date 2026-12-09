using System.Security.Cryptography;
using System.Text;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>
/// Somewhere a notification is sent besides the inbox: a person's own channel, or a group's shared one (ADR019).
/// </summary>
/// <remarks>
/// One aggregate for every channel, because a delivery asks all of them at once which connected destinations along a
/// chain want a topic. Nothing is sent to one until it is connected, so nobody can point a team's notifications at an
/// address they cannot read.
/// </remarks>
public class NotificationDestination : AuditableEntity<Principal>, IAggregateRoot
{
    /// <summary>How long a code sent to prove an address stays good.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromHours(24);

    public DestinationOwner OwnerType { get; private set; }

    public Guid OwnerId { get; private set; }

    /// <summary>Where it sends. The address decides the channel.</summary>
    public NotificationAddress Address { get; private set; } = null!;

    public NotificationChannel Channel => Address.Channel;

    private readonly List<NotificationTopic> _topics = [];

    public IReadOnlyCollection<NotificationTopic> Topics => _topics.AsReadOnly();

    /// <summary>For a group's destination only: whether what its subgroups own reaches it too.</summary>
    public bool IncludeSubgroups { get; private set; }

    public bool IsPaused { get; private set; }

    public DestinationConnection Connection { get; private set; }

    public DateTimeOffset? ConnectedAt { get; private set; }

    /// <summary>The hash of the code sent to the address. The code itself is never kept.</summary>
    public string? CodeHash { get; private set; }

    public DateTimeOffset? CodeExpiresAt { get; private set; }

    /// <summary>
    /// Where the latest code was posted, for a channel that edits its messages: a Slack or Teams conversation.
    /// </summary>
    public string? CodePostedIn { get; private set; }

    /// <summary>That message's id there: Slack's timestamp, Teams' activity id.</summary>
    public string? CodePostedAs { get; private set; }

    public bool IsConnected => Connection == DestinationConnection.Connected;

    // EF Core
    protected NotificationDestination() { }

    private NotificationDestination(
        DestinationOwner ownerType,
        Guid ownerId,
        NotificationAddress address,
        IEnumerable<NotificationTopic> topics,
        bool includeSubgroups,
        Guid? createdById)
        : base(createdById)
    {
        if (ownerId == Guid.Empty)
            throw new OrchestratorDomainException("A destination belongs to a person or a group.");

        ArgumentNullException.ThrowIfNull(address);

        if (address.Owner != ownerType)
        {
            throw new OrchestratorDomainException(ownerType == DestinationOwner.Person
                ? "A person's destination is their account's email, their Slack or their Teams."
                : "A group's destination is an email address, a Slack channel or a Teams channel.");
        }

        OwnerType = ownerType;
        OwnerId = ownerId;
        Address = address;
        IncludeSubgroups = includeSubgroups;
        ApplyTopics(topics);
    }

    /// <summary>
    /// What a person's own email carries until they choose: what waits on their decision. That is what somebody away
    /// from the Portal most needs to hear of.
    /// </summary>
    public static IReadOnlyList<NotificationTopic> DefaultPersonalTopics { get; } =
        [NotificationTopic.PlanApprovalNeeded, NotificationTopic.ReleaseApprovalNeeded];

    /// <summary>
    /// A person's own email, connected at once, because the address is their account's, which Identity has proved.
    /// </summary>
    /// <param name="createdById">
    /// Null when the platform made it, the first time one of its default topics was owed.
    /// </param>
    public static NotificationDestination PersonalEmail(Guid userId, IEnumerable<NotificationTopic> topics, Guid? createdById) =>
        ForPerson(userId, new AccountEmailAddress(), topics, createdById);

    /// <summary>
    /// A person's own destination. Their account's email is connected at once. Their Slack or Teams waits until they
    /// enter the code sent there, so nobody has another person's direct messages sent to them.
    /// </summary>
    public static NotificationDestination ForPerson(
        Guid userId,
        NotificationAddress address,
        IEnumerable<NotificationTopic> topics,
        Guid? createdById)
    {
        var destination = new NotificationDestination(
            DestinationOwner.Person, userId, address, topics, includeSubgroups: false, createdById);

        return address is AccountEmailAddress ? destination.ConnectedAtOnce() : destination.WaitingForItsCode();
    }

    /// <summary>A group's address, waiting until somebody enters the code sent to it.</summary>
    public static NotificationDestination ForGroup(
        Guid groupId,
        NotificationAddress address,
        IEnumerable<NotificationTopic> topics,
        bool includeSubgroups,
        Guid? createdById) =>
        new NotificationDestination(DestinationOwner.Group, groupId, address, topics, includeSubgroups, createdById)
            .WaitingForItsCode();

    private NotificationDestination ConnectedAtOnce()
    {
        Connection = DestinationConnection.Connected;
        ConnectedAt = CreatedAt;

        RaiseDomainEvent(new NotificationDestinationAddedDomainEvent(
            Id, OwnerType.ToString(), OwnerId, Channel.ToString(), Address.To, TopicNames));
        return this;
    }

    private NotificationDestination WaitingForItsCode()
    {
        Connection = DestinationConnection.Pending;

        RaiseDomainEvent(new NotificationDestinationAddedDomainEvent(
            Id, OwnerType.ToString(), OwnerId, Channel.ToString(), Address.To, TopicNames));
        RaiseDomainEvent(new NotificationDestinationConnectRequestedDomainEvent(Id, Address.To!));
        return this;
    }

    /// <summary>Whether a notification of <paramref name="topic"/> is sent here now.</summary>
    public bool Wants(NotificationTopic topic) => IsConnected && !IsPaused && _topics.Contains(topic);

    public void ReplaceTopics(IEnumerable<NotificationTopic> topics, Guid? modifiedById)
    {
        var wanted = topics.Distinct().Order().ToList();

        if (wanted.SequenceEqual(_topics.Order()))
            return;

        ApplyTopics(wanted);
        Touch(modifiedById);
        RaiseDomainEvent(new NotificationDestinationTopicsChangedDomainEvent(Id, TopicNames));
    }

    public void ChangeSubgroups(bool includeSubgroups, Guid? modifiedById)
    {
        RequireGroup("cover subgroups");

        if (IncludeSubgroups == includeSubgroups)
            return;

        IncludeSubgroups = includeSubgroups;
        Touch(modifiedById);
        RaiseDomainEvent(new NotificationDestinationSubgroupsChangedDomainEvent(Id, includeSubgroups));
    }

    public void Pause(Guid? modifiedById) => SetPaused(true, modifiedById);

    public void Resume(Guid? modifiedById) => SetPaused(false, modifiedById);

    /// <summary>
    /// Keeps the hash of a code about to be sent to the address, and replaces any earlier one. Only the code in the
    /// latest message works.
    /// </summary>
    public void IssueCode(string code, DateTimeOffset at)
    {
        if (IsConnected)
            throw new OrchestratorDomainException("This destination is connected already.");
        if (string.IsNullOrWhiteSpace(code))
            throw new OrchestratorDomainException("A code is needed.");

        CodeHash = Hash(code.Trim());
        CodeExpiresAt = at + CodeLifetime;
        ConcurrencyToken++;

        RaiseDomainEvent(new NotificationDestinationCodeIssuedDomainEvent(Id, Address.To ?? string.Empty, CodeExpiresAt.Value));
    }

    /// <summary>Asks for another code to be sent, for one that expired or never arrived.</summary>
    public void RequestCode(Guid? modifiedById)
    {
        if (IsConnected)
            throw new OrchestratorDomainException("This destination is connected already.");

        Touch(modifiedById);
        RaiseDomainEvent(new NotificationDestinationConnectRequestedDomainEvent(Id, Address.To ?? string.Empty));
    }

    /// <summary>Connects it, when <paramref name="code"/> is the one last sent and still good.</summary>
    public void Connect(string code, DateTimeOffset at, Guid? modifiedById)
    {
        if (IsConnected)
            return;
        if (CodeHash is null || CodeExpiresAt is not { } expires)
            throw new OrchestratorDomainException("No code has been sent yet. Ask for one to be sent.");
        if (at > expires)
            throw new OrchestratorDomainException("That code has expired. Ask for a new one.");
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Hash(code.Trim())), Encoding.UTF8.GetBytes(CodeHash)))
            throw new OrchestratorDomainException("That is not the code that was sent.");

        Connection = DestinationConnection.Connected;
        ConnectedAt = at;
        CodeHash = null;
        CodeExpiresAt = null;
        Touch(modifiedById);
        RaiseDomainEvent(new NotificationDestinationConnectedDomainEvent(Id, Address.To));

        if (CodePostedIn is { } postedIn && CodePostedAs is { } postedAs)
            RaiseDomainEvent(new NotificationDestinationCodePostSettledDomainEvent(Id, OwnerType.ToString(), Channel.ToString(), postedIn, postedAs, Connected: true));
    }

    /// <summary>
    /// Keeps where the latest code was posted, so the post can say what became of its code (connected, or replaced by
    /// a newer one) rather than go on showing a code that no longer works.
    /// </summary>
    /// <remarks>
    /// The Worker records the post after it is made, so the code may already have been entered. Then the post is
    /// settled as it is recorded. One edit at most per call, since a commit starts one per destination: connected,
    /// an earlier post already said so when its code was entered.
    /// </remarks>
    public void RecordCodePost(string postedIn, string postedAs)
    {
        if (string.IsNullOrWhiteSpace(postedIn) || string.IsNullOrWhiteSpace(postedAs))
            throw new OrchestratorDomainException("Where the code was posted is needed.");
        if (CodePostedIn == postedIn && CodePostedAs == postedAs)
            return;

        var (earlierIn, earlierAs) = (CodePostedIn, CodePostedAs);

        CodePostedIn = postedIn;
        CodePostedAs = postedAs;
        ConcurrencyToken++;

        if (IsConnected)
            RaiseDomainEvent(new NotificationDestinationCodePostSettledDomainEvent(Id, OwnerType.ToString(), Channel.ToString(), postedIn, postedAs, Connected: true));
        else if (earlierIn is not null && earlierAs is not null)
            RaiseDomainEvent(new NotificationDestinationCodePostSettledDomainEvent(Id, OwnerType.ToString(), Channel.ToString(), earlierIn, earlierAs, Connected: false));
    }

    public void Remove(Guid? removedById)
    {
        Touch(removedById);
        RaiseDomainEvent(new NotificationDestinationRemovedDomainEvent(Id, OwnerType.ToString(), Channel.ToString(), Address.To));
    }

    private IReadOnlyList<string> TopicNames => [.. _topics.Select(topic => topic.ToString())];

    private void ApplyTopics(IEnumerable<NotificationTopic> topics)
    {
        var wanted = topics.Distinct().ToList();

        if (wanted.Any(topic => !Enum.IsDefined(topic)))
            throw new OrchestratorDomainException("A topic named is not one the platform sends.");

        _topics.Clear();
        _topics.AddRange(wanted.Order());
    }

    private void SetPaused(bool paused, Guid? modifiedById)
    {
        if (IsPaused == paused)
            return;

        IsPaused = paused;
        Touch(modifiedById);
        RaiseDomainEvent(new NotificationDestinationPausedDomainEvent(Id, paused));
    }

    private void RequireGroup(string what)
    {
        if (OwnerType != DestinationOwner.Group)
            throw new OrchestratorDomainException($"Only a group's destination can {what}.");
    }

    private static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}
