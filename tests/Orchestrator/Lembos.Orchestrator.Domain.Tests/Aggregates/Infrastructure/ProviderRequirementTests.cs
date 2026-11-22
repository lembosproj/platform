using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// A provider a module needs is one record per way the platform answers it — a target's, nothing, the module's own, or
/// none the platform configures — sorted once from the source table, so only a target's says which target and key
/// (ADR011).
/// </summary>
[TestClass]
public class ProviderRequirementTests
{
    [TestMethod]
    public void WhatAModuleSays_IsSortedByTheSourceTable()
    {
        // When
        var dns = ProviderRequirement.For("aws", "registry.opentofu.org/hashicorp/aws", "dns");
        var random = ProviderRequirement.For("random", "random");
        var cluster = ProviderRequirement.For("kubernetes", "hashicorp/kubernetes", configuredByModule: true);
        var widgets = ProviderRequirement.For("acme", "acme/widgets");

        // Then
        var targeted = Assert.IsInstanceOfType<TargetedProviderRequirement>(dns);
        Assert.AreEqual(ExecutionTargetType.AwsAccount, targeted.TargetType);
        Assert.AreEqual(TargetKey.Parse("aws.dns"), targeted.Key);
        Assert.AreEqual("hashicorp/aws", targeted.Source);
        Assert.IsInstanceOfType<CredentiallessProviderRequirement>(random);
        Assert.AreEqual("hashicorp/random", random.Source);
        Assert.IsInstanceOfType<ModuleConfiguredProviderRequirement>(cluster);
        Assert.IsInstanceOfType<UnsupportedProviderRequirement>(widgets);
    }

    // Why: what a module configures itself is never handed anything, so even a source no target configures is the
    // module's to answer — refusing it would block a publish over a provider the platform never touches.
    [TestMethod]
    public void AProviderTheModuleConfigures_IsItsOwn_WhateverItsSource()
    {
        var own = ProviderRequirement.For("acme", "acme/widgets", configuredByModule: true);

        Assert.IsInstanceOfType<ModuleConfiguredProviderRequirement>(own);
    }

    // Why: each case says something of its source — a target type, no credential, none the platform configures. Built
    // directly against another case's source, it would say what the table does not.
    [TestMethod]
    public void ACase_BuiltForASourceOfAnother_IsRefused()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new TargetedProviderRequirement("random", "hashicorp/random"));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new CredentiallessProviderRequirement("aws", "hashicorp/aws"));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new UnsupportedProviderRequirement("aws", "hashicorp/aws"));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new UnsupportedProviderRequirement("tls", "hashicorp/tls"));
    }

    [TestMethod]
    public void AProviderWithNoSource_IsRefused()
    {
        var requirement = () => ProviderRequirement.For("aws", " ");

        Assert.Contains("names no source", Assert.ThrowsExactly<OrchestratorDomainException>(requirement).Message);
    }

    // Why: a record's own equality compares a list by reference, so two readings of one module built apart would look
    // different, and every check would record the same reading again as a change.
    [TestMethod]
    public void TwoReadingsOfOneModule_BuiltApart_AreTheSame()
    {
        ProviderReading first = new ProvidersRead("oci://ghcr.io/acme/net:1", "sha256:ABC", [ProviderRequirement.For("aws", "hashicorp/aws")]);
        ProviderReading second = new ProvidersRead("oci://ghcr.io/acme/net:1", "sha256:abc", [ProviderRequirement.For("aws", "aws")]);

        Assert.AreEqual(first, second);
        Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
        Assert.AreNotEqual(first, new ProvidersUnreadable("oci://ghcr.io/acme/net:1", "sha256:abc", "no module at that path"));
    }

    [TestMethod]
    public void AnUnreadableModule_SaysWhy()
    {
        var reading = () => new ProvidersUnreadable("oci://ghcr.io/acme/net:1", "sha256:abc", " ");

        Assert.ThrowsExactly<OrchestratorDomainException>(reading);
    }
}
