using Lembos.AppHost.Platform;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.AppHost.Tests;

/// <summary>
/// Whether an installation credential holds a secret, as the app host, the Orchestrator's settings and the domain
/// each answer it.
/// </summary>
[TestClass]
public class InstallationCredentialSecretTests
{
    // Why: the app host cannot reference the domain, so it keeps its own list. When the Azure and Google types came,
    // that list and the Orchestrator's fell behind: the app host asked for a secret the domain then refused, and the
    // Orchestrator refused to start without one.
    [TestMethod]
    public void TheAppHost_AnswersAsTheDomainDoes_ForEveryType()
    {
        foreach (var type in Enum.GetValues<CredentialType>())
        {
            foreach (var username in new[] { null, "lembos" })
            {
                // Given
                var declared = new InstallationCredential { Type = type.ToString(), Username = username };

                // When
                var holdsSecret = declared.HoldsSecret;

                // Then
                Assert.AreEqual(
                    CredentialIdentity.HoldsSecretFor(type, signsIn: username is not null), holdsSecret,
                    $"The app host and the domain disagree on whether {type} (username: {username ?? "none"}) holds a secret.");
            }
        }
    }

    // Why: the Orchestrator checks its settings at startup, before the domain sees a credential. A type that holds
    // no secret must start without one.
    [TestMethod]
    public void TheOrchestrator_StartsWithoutASecret_ForEveryTypeThatHoldsNone()
    {
        foreach (var type in Enum.GetValues<CredentialType>().Where(type => !CredentialIdentity.HoldsSecretFor(type)))
        {
            // Given
            var config = new CredentialsConfig
            {
                Installation = { ["declared"] = new InstallationCredentialConfig { Type = type.ToString() } }
            };

            // When
            var failures = config.Validate().ToList();

            // Then
            Assert.IsEmpty(failures, $"{type} was refused without a secret: {string.Join(" ", failures)}");
        }
    }
}
