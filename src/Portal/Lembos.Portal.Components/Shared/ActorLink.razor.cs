using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class ActorLink : ComponentBase
{
    [Parameter] public IActorFields? Actor { get; set; }

    /// <summary>Shown when there is no actor at all.</summary>
    [Parameter] public string Fallback { get; set; } = "The platform";

    /// <summary>The entity type whose page an actor links to.</summary>
    private static EntityType? TypeOf(IActorFields actor) => actor.Type switch
    {
        ActorType.User => EntityTypes.Users,
        ActorType.ServiceAccount => EntityTypes.ServiceAccounts,
        _ => null
    };

    private static string NameOf(IActorFields actor) =>
        actor.Name is { Length: > 0 } name ? name
        : actor.Type == ActorType.ServiceAccount ? "A service"
        : "A user";
}
