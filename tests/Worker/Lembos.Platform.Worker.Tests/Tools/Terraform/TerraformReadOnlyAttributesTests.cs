using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>Which attributes the provider alone sets, read from <c>providers schema -json</c>.</summary>
[TestClass]
public sealed class TerraformReadOnlyAttributesTests
{
    // Why: only an attribute no configuration can set is read only. Counted out by "computed" alone, an optional one,
    // which a module or a person can change, would hide real drift.
    [TestMethod]
    public void ReadOnly_IsComputedAndNeitherOptionalNorRequired_AndNeverTheId()
    {
        // Given
        const string schema = """
            { "format_version": "1.0", "provider_schemas": { "registry.terraform.io/hashicorp/aws": { "resource_schemas": {
              "aws_db_instance": { "version": 2, "block": { "attributes": {
                "id": { "type": "string", "computed": true },
                "latest_restorable_time": { "type": "string", "computed": true },
                "endpoint": { "type": "string", "computed": true },
                "domain_dns_ips": { "type": ["list", "string"], "optional": true, "computed": true },
                "instance_class": { "type": "string", "required": true }
              } } },
              "aws_s3_bucket_policy": { "version": 0, "block": { "attributes": {
                "bucket": { "type": "string", "required": true }
              } } }
            } } } }
            """;

        // When
        var readOnly = TerraformReadOnlyAttributes.Of(schema)!;

        // Then
        Assert.AreSequenceEqual(["endpoint", "latest_restorable_time"], readOnly["aws_db_instance"].ToList());
        Assert.IsFalse(readOnly.ContainsKey("aws_s3_bucket_policy"));
    }

    [TestMethod]
    public void ADocumentThatIsNotASchema_IsReadAsNothing()
    {
        Assert.IsNull(TerraformReadOnlyAttributes.Of("not json"));
        Assert.IsNull(TerraformReadOnlyAttributes.Of("""{ "format_version": "1.0" }"""));
    }
}
