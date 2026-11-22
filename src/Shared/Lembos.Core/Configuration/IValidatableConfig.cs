namespace Lembos.Core.Configuration;

/// <summary>Configuration that can say what is wrong with it.</summary>
/// <remarks>
/// The configuration types implement it themselves, because the rules are almost always about two settings in the same
/// object. It returns messages rather than throwing, so a host can report every failure in one pass.
/// </remarks>
public interface IValidatableConfig
{
    /// <summary>What is wrong, one message per problem. Empty means valid.</summary>
    /// <remarks>
    /// Each message should name the setting in configuration-path form and say what the consequence is.
    /// "Directory:Schedule:Interval is 00:00:00" is findable; "invalid interval" is not.
    /// </remarks>
    IEnumerable<string> Validate();
}
