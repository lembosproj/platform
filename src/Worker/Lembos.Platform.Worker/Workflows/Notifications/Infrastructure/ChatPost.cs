using System.Text.Json.Serialization;

namespace Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;

/// <summary>A message a chat holds and can edit, with a record per channel, since each names it differently.</summary>
/// <remarks>
/// Carried in workflow history inside a record, never as an argument of its own. An argument is written as the type it
/// is, and only a property of this type is written with the member that says which channel it is.
/// </remarks>
[JsonPolymorphic]
[JsonDerivedType(typeof(SlackPost), "Slack")]
[JsonDerivedType(typeof(TeamsPost), "Teams")]
public abstract record ChatPost
{
    /// <summary>The conversation it is in: Slack's channel or direct message, Teams' thread or chat.</summary>
    [JsonIgnore]
    public abstract string In { get; }

    /// <summary>Its id there: Slack's timestamp, Teams' activity id.</summary>
    [JsonIgnore]
    public abstract string As { get; }
}
