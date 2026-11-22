using System.Text.Json;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// Reading what Terraform said about the values it produced.
/// </summary>
/// <remarks>
/// <c>terraform output -json</c> does not print values. It prints an object per output carrying the value,
/// its type, and whether the module author marked it sensitive — and the executor used to unwrap that to
/// the value alone. What that cost was not obvious: a kubeconfig and a cluster name arrived at the Portal
/// indistinguishable, so both were rendered in full on a page somebody might be sharing a screen with.
/// <para>
/// The fixtures are the real shape, including a sensitive output whose name gives nothing away and a
/// public one whose name reads like a secret. Those two are why this is read rather than guessed.
/// </para>
/// </remarks>
[TestClass]
public class TerraformOutputReaderTests
{
    /// <summary>What <c>terraform output -json</c> prints for an EKS foundation.</summary>
    private const string Outputs = """
        {
          "cluster_name": { "sensitive": false, "type": "string", "value": "northwind-eu-west" },
          "cluster_ca_certificate": { "sensitive": true, "type": "string", "value": "LS0tLS1CRUdJTg==" },
          "key_arn": { "sensitive": false, "type": "string", "value": "arn:aws:kms:eu-west-1:1:key/abc" },
          "node_groups": { "sensitive": false, "type": ["list","string"], "value": ["a","b"] }
        }
        """;

    // Why: the wrapper is what every consumer would otherwise have to unwrap, and the shape of the flat
    // document is what `environment.outputs.*` resolves against.
    [TestMethod]
    public void FlatteningKeepsTheValuesAndDropsTheWrapper()
    {
        using var document = JsonDocument.Parse(TerraformOutputReader.Flatten(Outputs));

        Assert.AreEqual("northwind-eu-west", document.RootElement.GetProperty("cluster_name").GetString());
        Assert.AreEqual(
            JsonValueKind.Array, document.RootElement.GetProperty("node_groups").ValueKind);

        // No wrapper left behind: a consumer reading .value off this would get nothing.
        Assert.AreEqual(
            JsonValueKind.String, document.RootElement.GetProperty("cluster_ca_certificate").ValueKind);
    }

    // Why: this is the flag that was being thrown away, and it is the module author's judgement rather
    // than something the platform can work out.
    [TestMethod]
    public void OnlyTheOutputsTerraformMarkedSensitiveAreReported()
    {
        var sensitive = TerraformOutputReader.SensitiveNames(Outputs);

        Assert.AreSequenceEqual(["cluster_ca_certificate"], [.. sensitive], SequenceOrder.InAnyOrder);
    }

    // Why: guessing from the name is the alternative, and it is wrong in both directions. `key_arn` is a
    // public identifier that reads like a secret; the certificate is a secret that does not.
    [TestMethod]
    public void APublicOutputWhoseNameReadsLikeASecretIsNotMasked()
    {
        Assert.DoesNotContain("key_arn", TerraformOutputReader.SensitiveNames(Outputs));
    }

    // Why: a run that produced nothing is ordinary — a plan that found no changes reads outputs from
    // existing state and can legitimately find none — and it must not throw on the way to being recorded.
    [TestMethod]
    public void AnEmptyDocumentIsNotAFailure()
    {
        Assert.AreEqual("{}", TerraformOutputReader.Flatten(""));
        Assert.IsEmpty(TerraformOutputReader.SensitiveNames(""));
        Assert.IsEmpty(TerraformOutputReader.SensitiveNames("{}"));
    }
}

/// <summary>
/// Which cached providers a failing run throws away.
/// </summary>
/// <remarks>
/// The purge used to empty the whole cache, which fixed the one broken provider by discarding every
/// working one beside it — several hundred megabytes re-downloaded, charged to every run that followed.
/// With several runs in flight in one process it was worse than slow: it deleted entries their plans were
/// still linking.
/// </remarks>
[TestClass]
public class PluginCacheScopeTests
{
    // Why: terraform names the provider it could not verify, so the cache does not have to be emptied to
    // clear one bad entry.
    [TestMethod]
    public void ThePurgeIsScopedToTheProviderTheFailureNames()
    {
        const string transcript =
            "Error: Failed to install provider\n"
            + "\n"
            + "Error while installing registry.terraform.io/hashicorp/aws v5.31.0: the local package for\n"
            + "registry.terraform.io/hashicorp/aws 5.31.0 does not match any of the checksums recorded in\n"
            + "the dependency lock file.";

        Assert.IsTrue(PluginCacheLock.ReportsCorruption(transcript));

        Assert.AreSequenceEqual(
            ["registry.terraform.io/hashicorp/aws"], [.. PluginCacheLock.CorruptProviders(transcript)], SequenceOrder.InAnyOrder);
    }

    // Why: an exec-format error names the plugin by its path, and the address is in the middle of it.
    [TestMethod]
    public void AProviderNamedInsideAPluginPathIsFound()
    {
        const string transcript =
            "Error: Failed to load plugin schemas\n"
            + ".terraform/providers/registry.terraform.io/hashicorp/kubernetes/2.27.0/darwin_arm64/"
            + "terraform-provider-kubernetes_v2.27.0_x5: fork/exec: exec format error";

        Assert.IsTrue(PluginCacheLock.ReportsCorruption(transcript));

        CollectionAssert.Contains(
            PluginCacheLock.CorruptProviders(transcript).ToArray(),
            "registry.terraform.io/hashicorp/kubernetes");
    }

    // Why: emptying the cache is still the answer when nothing narrower is available, and an empty result
    // is how the caller is told to do that. Saying "purge nothing" would leave a broken cache broken.
    [TestMethod]
    public void ATranscriptNamingNoProviderFallsBackToEmptyingTheCache()
    {
        const string transcript =
            "Error: plugin failed to negotiate the initial go-plugin protocol handshake";

        Assert.IsTrue(PluginCacheLock.ReportsCorruption(transcript));
        Assert.IsEmpty(PluginCacheLock.CorruptProviders(transcript));
    }

    // Why: a plan that failed on its configuration must not cost the fleet its provider cache.
    [TestMethod]
    public void AnOrdinaryFailureIsNotCacheCorruption()
    {
        const string transcript =
            "Error: Invalid value for variable\n\n  on main.tf line 12: 12: variable \"region\" {";

        Assert.IsFalse(PluginCacheLock.ReportsCorruption(transcript));
    }

    // Why: terraform wraps its diagnostics at about eighty columns, so every one of these signatures is
    // long enough to be split across two lines by a message that started further along. Matched literally,
    // the recovery they exist to trigger fired or not depending on where the phrase happened to fall — and
    // when it did not fire, a partial download poisoned every run until somebody cleared it by hand.
    [TestMethod]
    public void ASignatureWrappedAcrossLinesIsStillRecognised()
    {
        const string wrapped =
            "the local package for registry.terraform.io/hashicorp/aws 5.31.0 does not match any of\n"
            + "the checksums recorded in the dependency lock file";

        Assert.IsTrue(PluginCacheLock.ReportsCorruption(wrapped));
    }

    // Why: this is the incident. Terraform links a provider out of the shared cache into every workspace
    // using it and execs it again on every phase, so deleting one while other runs are going pulls the
    // binary out from under them — and what they report is the same corruption that triggered the delete.
    // One partial download became four failed runs and three more deletions.
    [TestMethod]
    public async Task AProviderIsNotThrownAwayWhileAnotherRunIsReadingTheCache()
    {
        var cache = Path.Combine(Path.GetTempPath(), $"lembos-cache-{Guid.NewGuid():N}");
        var provider = Path.Combine(cache, "registry.terraform.io", "hashicorp", "aws");
        System.IO.Directory.CreateDirectory(provider);

        var logger = NullLogger.Instance;

        try
        {
            // A run is using the cache, and another has just found the same provider unusable.
            using var reader = await PluginCacheLock.UseAsync(cache, logger, TestContext.CancellationToken);

            PluginCacheLock.MarkSuspect(
                "the local package for registry.terraform.io/hashicorp/aws 5.31.0 does not match any of "
                + "the checksums recorded in the dependency lock file");

            // A third run arrives. It must not clear the entry the first is still reading, and it must not
            // wait forever for it either — so it proceeds and leaves the entry for the next arrival.
            using var joining = await PluginCacheLock.UseAsync(cache, logger, TestContext.CancellationToken);

            Assert.IsTrue(
                System.IO.Directory.Exists(provider),
                "The provider was deleted while a run was still reading it, which is the failure this "
                + "exists to prevent.");
        }
        finally
        {
            System.IO.Directory.Delete(cache, recursive: true);
            File.Delete(cache.TrimEnd(Path.DirectorySeparatorChar) + ".lock");
        }
    }

    // Why: an output block declares no type, so what Terraform reports beside a value is the only word on it. Dropped,
    // a version's output row reads "any" for ever; kept as JSON Schema, in the words a variable's type is kept in, the
    // instance's page shows it and a later draft's import can offer it.
    [TestMethod]
    public void EachOutputsType_IsKeptAsJsonSchema_InTheWordsAVariablesTypeTakes()
    {
        // Given
        const string reported = """
            {
              "name": { "sensitive": false, "type": "string", "value": "web" },
              "ports": { "sensitive": false, "type": ["list", "number"], "value": [80] },
              "zones": { "sensitive": false, "type": ["set", "string"], "value": ["a"] },
              "tags": { "sensitive": false, "type": ["map", "string"], "value": {} },
              "endpoint": { "sensitive": true, "type": ["object", { "host": "string", "port": "number" }], "value": {} },
              "pair": { "sensitive": false, "type": ["tuple", ["string", "bool"]], "value": ["a", true] },
              "anything": { "sensitive": false, "type": "dynamic", "value": 1 }
            }
            """;

        // When
        var types = TerraformOutputReader.Types(reported);

        // Then
        Assert.AreEqual("""{"type":"string"}""", types["name"]);
        Assert.AreEqual("""{"type":"array","items":{"type":"number"}}""", types["ports"]);
        Assert.AreEqual("""{"type":"array","items":{"type":"string"},"uniqueItems":true}""", types["zones"]);
        Assert.AreEqual("""{"type":"object","additionalProperties":{"type":"string"}}""", types["tags"]);
        Assert.AreEqual(
            """{"type":"object","properties":{"host":{"type":"string"},"port":{"type":"number"}},"required":["host","port"],"additionalProperties":false}""",
            types["endpoint"]);
        Assert.AreEqual(
            """{"type":"array","prefixItems":[{"type":"string"},{"type":"boolean"}],"items":false,"minItems":2,"maxItems":2}""",
            types["pair"]);
        Assert.IsFalse(types.ContainsKey("anything"));
    }

    public TestContext TestContext { get; set; } = null!;
}
