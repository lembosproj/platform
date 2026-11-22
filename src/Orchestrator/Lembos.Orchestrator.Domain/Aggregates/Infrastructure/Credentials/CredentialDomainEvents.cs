using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>
/// Of the events in this file, only the check request starts a workflow: a use looks its credential up when it happens,
/// so nothing has to be told. They are recorded because an auditor asks who could authenticate as what, where and from
/// when. No event carries the secret.
/// </summary>
public record CredentialRegisteredDomainEvent(Guid EntityId, string Name, string Type) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-registered";

    public string Describe() => $"Registered as {EventWording.Name(Name)}: {Term(Type)}";
}

/// <summary>The installation's configuration declared it, on the first start that read the entry.</summary>
public record CredentialDeclaredDomainEvent(Guid EntityId, string Name, string Type) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-declared";

    public string Describe() => $"Declared by the installation as {EventWording.Name(Name)}: {Term(Type)}";
}

/// <summary>
/// A credential registered in the Portal stopped opening prefixes that the installation now declares for another
/// credential. This says where the prefixes went.
/// </summary>
public record CredentialPrefixesYieldedDomainEvent(
    Guid EntityId,
    string Name,
    string SourceType,
    IReadOnlyList<string> UrlPrefixes,
    string DeclaredCredentialName) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-prefixes-yielded";

    public string Describe() =>
        $"No longer opens {List(UrlPrefixes)}: the installation declares {EventWording.Name(DeclaredCredentialName)} for them";
}

/// <summary>Its declaration changed (who it is, its description or its owner), and a start applied it.</summary>
public record CredentialDeclarationChangedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-declaration-changed";

    public string Describe() => "Changed in the installation's configuration";
}

public record CredentialRenamedDomainEvent(Guid EntityId, string OldName, string NewName) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-renamed";

    public string Describe() => Renamed(OldName, NewName);
}

public record CredentialRotatedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-rotated";

    public string Describe() => "Secret rotated";
}

/// <summary>The last fact about a removed credential, so the trail shows that it went after the row is gone.</summary>
public record CredentialRemovedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-removed";

    public string Describe() => "Removed";
}

public record CredentialDescriptionChangedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-description-changed";

    public string Describe() => "Description changed";
}

/// <summary>The credential now opens different sources — the change that decides where its secret is sent.</summary>
/// <param name="OldUrlPrefixes">Empty when it did not open this type of source before.</param>
/// <param name="NewUrlPrefixes">Empty when it no longer does.</param>
public record CredentialSourceAccessChangedDomainEvent(
    Guid EntityId,
    string Name,
    string SourceType,
    IReadOnlyList<string> OldUrlPrefixes,
    IReadOnlyList<string> NewUrlPrefixes) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-source-access-changed";

    public string Describe() => Delta($"{Term(SourceType)} sources it opens", OldUrlPrefixes, NewUrlPrefixes);
}

/// <summary>Dispatched: the credential should be presented to its issuer and wherever it is used.</summary>
public record CredentialCheckRequestedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-check-requested";

    public string Describe() => "Check where it is used requested";
}

/// <summary>
/// A check ended without answering an ask, because it could not ask. The ask is closed and the last answer stays. A
/// person decides whether to ask again (ADR018).
/// </summary>
public record CredentialCheckRequestClosedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-check-request-closed";

    public string Describe() => "Check where it is used ended unanswered";
}

public record CredentialDirectoryUseChangedDomainEvent(Guid EntityId, string Name, bool Used) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => Used ? "credential-directory-use-started" : "credential-directory-use-stopped";

    public string Describe() => Used ? "Now reads the directory" : "No longer reads the directory";
}

public record CredentialNotificationsUseChangedDomainEvent(Guid EntityId, string Name, bool Used) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => Used ? "credential-notifications-use-started" : "credential-notifications-use-stopped";

    public string Describe() => Used ? "Now posts the platform's notifications" : "No longer posts the platform's notifications";
}

public record CredentialMailUseChangedDomainEvent(Guid EntityId, string Name, bool Used) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => Used ? "credential-mail-use-started" : "credential-mail-use-stopped";

    public string Describe() => Used ? "Now sends the platform's mail" : "No longer sends the platform's mail";
}

/// <summary>Raised only when the answer changes, so it marks when a use stopped or started working.</summary>
/// <param name="Scope">Which part of the purpose it is about — for source access, the type of source.</param>
/// <param name="CheckId">
/// The group execution of the check that found it, so whatever reports the change can open the check. Null for an
/// answer that no check recorded, such as a directory sync's.
/// </param>
public record CredentialVerificationChangedDomainEvent(
    Guid EntityId,
    string Name,
    string Purpose,
    string? Scope,
    string Status,
    string? Message,
    Guid? CheckId = null) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Credential;
    public string EventName => "credential-verification-changed";

    /// <summary>The purpose a credential's own check is recorded under: asked of its issuer, not of a use.</summary>
    public const string OwnCheck = "Identity";

    public string Describe() =>
        Because(Purpose == OwnCheck
                ? $"Asked of its issuer, found it {Term(Status)}"
                : $"Check for {Term(Purpose)}{(Scope is null ? "" : $" of {Term(Scope)} sources")} found it {Term(Status)}",
            Excerpt(Message));
}
