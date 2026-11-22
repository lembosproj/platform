namespace Lembos.Portal.Components.Configuration;

/// <summary>
/// The part of the Portal's configuration its components read.
/// </summary>
/// <remarks>
/// Components read an interface here, which the host's bound and validated configuration implements, rather than
/// <c>IConfiguration</c> injected into a component. A key read by name at render time fails as a blank where a link
/// should be, long after startup. The host's configuration is checked once, before anything runs. The host registers
/// the same object it composes against, so a component cannot read a value the host did not.
/// </remarks>
public interface IPortalConfiguration
{
    /// <summary>
    /// The Identity Server's address — the issuer the Portal signs in against, and where accounts live.
    /// </summary>
    string IdentityUrl { get; }
}
