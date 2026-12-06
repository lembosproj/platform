using Lembos.Core.Automation;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// What a drift check's step says it found, read from a refresh-only plan's <c>resource_drift</c>: each resource whose
/// real object is no longer what the state recorded, by its address and the names of what changed.
/// </summary>
[TestClass]
public sealed class TerraformDriftReaderTests
{
    private static string Plan(string drift) =>
        $$"""
          { "format_version": "1.2", "resource_drift": [{{drift}}] }
          """;

    // Why: a reader is shown what changed the way Terraform's own output shows it, values before and after; a value
    // Terraform marks sensitive must never leave the worker, or it would be shown to everyone who reads the check. The
    // whole resource is kept on each side, so a reader who turns Compact off sees each change among the rest.
    [TestMethod]
    public void AChangedResource_KeepsItsWholeValuesBeforeAndAfter_NamesWhatChanged_AndNamesWithoutValueWhatIsSensitive()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_s3_bucket.this", "change": { "actions": ["update"],
              "before": { "bucket": "orders", "tags": { "team": "a" }, "acl": "private", "password": "old-s3cret" },
              "after":  { "bucket": "orders", "tags": { "team": "b" }, "acl": "public-read", "password": "new-s3cret" },
              "before_sensitive": { "password": true },
              "after_sensitive": { "password": true, "tags": {} } } }
            """);

        // When
        var resource = TerraformDriftReader.Of(plan)!.Drifted.Single();

        // Then
        Assert.AreEqual("aws_s3_bucket.this", resource.Address);
        Assert.AreEqual(DriftChange.Changed, resource.Change);
        Assert.AreSequenceEqual(["acl", "password", "tags"], resource.Attributes.ToList());
        Assert.AreEqual("""{"acl":"private","bucket":"orders","tags":{"team":"a"}}""", resource.Before);
        Assert.AreEqual("""{"acl":"public-read","bucket":"orders","tags":{"team":"b"}}""", resource.After);
        Assert.AreSequenceEqual(["password"], resource.Sensitive!.ToList());
        Assert.DoesNotContain("s3cret", resource.Before + resource.After);
    }

    // Why: Terraform writes a side's marks as true, not as an object, when its whole value is sensitive. Read as no
    // marks, every value on that side would leave the worker and be shown to everyone who reads the check.
    [TestMethod]
    public void ASideMarkedSensitiveAsAWhole_KeepsNoValueOfEitherSide()
    {
        // Given
        var plan = Plan("""
            { "address": "random_password.db", "change": { "actions": ["update"],
              "before": { "length": 32, "result": "old-s3cret" },
              "after":  { "length": 40, "result": "new-s3cret" },
              "before_sensitive": true,
              "after_sensitive": true } }
            """);

        // When
        var resource = TerraformDriftReader.Of(plan)!.Drifted.Single();

        // Then
        Assert.AreSequenceEqual(["length", "result"], resource.Sensitive!.ToList());
        Assert.DoesNotContain("s3cret", resource.Before + resource.After);
        Assert.DoesNotContain("32", resource.Before + resource.After);
    }

    // Why: a resource whose whole values are too long to keep — a large policy beside the attribute that changed — still
    // shows what changed, as it did before the whole was kept, rather than nothing.
    [TestMethod]
    public void AResourceTooLongToKeepWhole_KeepsOnlyWhatChanged()
    {
        // Given
        var policy = new string('x', PlannedChangeList.MaxValues);
        var plan = Plan($$"""
            { "address": "aws_iam_role.this", "change": { "actions": ["update"],
              "before": { "policy": "{{policy}}", "max_session_duration": 3600 },
              "after":  { "policy": "{{policy}}", "max_session_duration": 7200 } } }
            """);

        // When
        var resource = TerraformDriftReader.Of(plan)!.Drifted.Single();

        // Then
        Assert.AreEqual("""{"max_session_duration":3600}""", resource.Before);
        Assert.AreEqual("""{"max_session_duration":7200}""", resource.After);
    }

    // Why: a sensitive mark can sit deep inside an attribute — one key of a map. Kept as a whole, the rest of the map
    // would carry the secret out beside the keys that are not.
    [TestMethod]
    public void AnAttributeMarkedSensitiveAnywhereInside_IsKeptOutWhole()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_lambda_function.this", "change": { "actions": ["update"],
              "before": { "environment": [{ "variables": { "LOG": "info", "TOKEN": "t-1" } }] },
              "after":  { "environment": [{ "variables": { "LOG": "debug", "TOKEN": "t-2" } }] },
              "before_sensitive": { "environment": [{ "variables": { "TOKEN": true } }] } } }
            """);

        // When
        var resource = TerraformDriftReader.Of(plan)!.Drifted.Single();

        // Then
        Assert.AreSequenceEqual(["environment"], resource.Sensitive!.ToList());
        Assert.AreEqual("{}", resource.Before);
        Assert.AreEqual("{}", resource.After);
    }

    // Why: a resource deleted by hand is the drift that matters most, and it has no "after" to compare; read as a
    // change with nothing changed, it would hide that what the module built is gone. Terraform lists what it held.
    [TestMethod]
    public void ADeletedResource_IsGone_WithWhatItHeld()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_iam_role.reader", "change": { "actions": ["delete"],
              "before": { "name": "reader", "description": null }, "after": null } }
            """);

        // When
        var resource = TerraformDriftReader.Of(plan)!.Drifted.Single();

        // Then
        Assert.AreEqual(DriftChange.Gone, resource.Change);
        Assert.IsEmpty(resource.Attributes);
        Assert.AreEqual("""{"name":"reader"}""", resource.Before);
        Assert.IsNull(resource.After);
    }

    // Why: one large value — a policy document — would fill the step's record; the attribute is still named, and the
    // log has its value.
    [TestMethod]
    public void ValuesLongerThanASideMayBe_AreLeftOut_AndTheAttributesStillNamed()
    {
        // Given
        var policy = new string('x', PlannedChangeList.MaxValues);
        var plan = Plan($$"""
            { "address": "aws_iam_policy.this", "change": { "actions": ["update"],
              "before": { "policy": "{{policy}}" }, "after": { "policy": "y" } } }
            """);

        // When
        var resource = TerraformDriftReader.Of(plan)!.Drifted.Single();

        // Then
        Assert.AreSequenceEqual(["policy"], resource.Attributes.ToList());
        Assert.IsNull(resource.Before);
    }

    // Why: a check lists every resource it read, as Argo CD lists every object, so "nothing changed" is read against
    // what was looked at. A data source is only read, never left anywhere, so it is no resource that stands; a module's
    // resources are under it; and what drifted is listed as drifted, not twice.
    [TestMethod]
    public void EveryManagedResourceInTheRefreshedState_IsListed_UnchangedUnlessItDrifted()
    {
        // Given
        var plan = """
            {
              "format_version": "1.2",
              "resource_drift": [
                { "address": "module.this.aws_s3_bucket.this", "change": { "actions": ["update"],
                  "before": { "acl": "private" }, "after": { "acl": "public-read" } } }
              ],
              "prior_state": { "values": { "root_module": {
                "resources": [
                  { "address": "data.aws_caller_identity.me", "mode": "data", "values": { "account_id": "1" } }
                ],
                "child_modules": [ { "address": "module.this", "resources": [
                  { "address": "module.this.aws_s3_bucket.this", "mode": "managed", "values": { "acl": "public-read" } },
                  { "address": "module.this.aws_db_instance.this", "mode": "managed",
                    "values": { "engine": "postgres", "password": "s3cret", "replicas": null },
                    "sensitive_values": { "password": true } }
                ] } ]
              } } }
            }
            """;

        // When
        var found = TerraformDriftReader.Of(plan)!;

        // Then
        Assert.AreSequenceEqual(["module.this.aws_s3_bucket.this"], found.Drifted.Select(resource => resource.Address).ToList());
        var unchanged = found.Unchanged!.Single();
        Assert.AreEqual("module.this.aws_db_instance.this", unchanged.Address);
        Assert.AreEqual("""{"engine":"postgres"}""", unchanged.Values);
        Assert.AreSequenceEqual(["password"], unchanged.Sensitive!.ToList());
    }

    // Why: what drifted is what is read; where the values of a large module come to more than a report keeps, the
    // unchanged resources give up theirs first.
    [TestMethod]
    public void ValuesBeyondWhatAReportKeeps_AreLeftOutOfTheResourcesUnchangedFirst()
    {
        // Given
        var side = $$"""{"policy":"{{new string('x', PlannedChangeList.MaxValues - 20)}}"}""";
        var drifted = new DriftedResource("a.drifted", DriftChange.Changed, ["policy"], side, side);
        var unchanged = Enumerable.Range(0, PlannedChangeList.MaxValuesInAll / side.Length)
            .Select(index => new UnchangedResource($"b.in_sync_{index:D3}", side))
            .ToList();

        // When
        var found = DriftFindings.Bounded([drifted], unchanged);

        // Then
        Assert.IsNotNull(found.Drifted.Single().Before);
        Assert.IsNull(found.Unchanged![^1].Values);
        Assert.IsNotNull(found.Unchanged[0].Values);
    }

    // Why: a refresh that found nothing leaves the list out of the document altogether; read as unreadable, every check
    // of an instance nobody touched would fail.
    [TestMethod]
    public void APlanWithNoDriftList_FoundNothing()
    {
        // Given / When
        var found = TerraformDriftReader.Of("""{ "format_version": "1.2" }""");

        // Then
        Assert.IsNotNull(found);
        Assert.IsEmpty(found.Drifted);
        Assert.AreEqual(0, found.Omitted);
    }

    // Why: a value written with other key order is the same value, and Terraform reorders nothing it did not change;
    // compared as text, such an attribute would be named as changed when it is not.
    [TestMethod]
    public void TheSameValueInAnotherKeyOrder_IsNotAChange_AndAReadIsNotDrift()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_s3_bucket.this", "change": { "actions": ["update"],
              "before": { "tags": { "a": "1", "b": "2" }, "acl": "private" },
              "after":  { "tags": { "b": "2", "a": "1" }, "acl": "public-read" } } },
            { "address": "data.aws_caller_identity.me", "change": { "actions": ["read"] } }
            """);

        // When
        var found = TerraformDriftReader.Of(plan)!;

        // Then
        Assert.AreSequenceEqual(["acl"], found.Drifted.Single().Attributes.ToList());
    }

    // Why: what the report keeps is bounded as a plan's changes are, sorted so two checks of the same drift read alike;
    // the rest are counted, and the log names every one.
    [TestMethod]
    public void ManyDriftedResources_AreSortedBounded_AndTheRestCounted()
    {
        // Given
        var plan = Plan(string.Join(",", Enumerable.Range(0, PlannedChangeList.MaxListed + 5).Reverse().Select(index =>
            $$"""{ "address": "terraform_data.r{{index:D3}}", "change": { "actions": ["delete"] } }""")));

        // When
        var found = TerraformDriftReader.Of(plan)!;

        // Then
        Assert.HasCount(PlannedChangeList.MaxListed, found.Drifted);
        Assert.AreEqual(5, found.Omitted);
        Assert.AreEqual("terraform_data.r000", found.Drifted[0].Address);
    }

    // Why: a check that cannot read what the tool found has not checked; read as "nothing found", it would clear a
    // placement's drift on a document it never understood.
    [TestMethod]
    public void AnUnreadableDocument_IsNotAFinding()
    {
        Assert.IsNull(TerraformDriftReader.Of("not json"));
        Assert.IsNull(TerraformDriftReader.Of(null));
    }

    // ── What a rule of the blueprint version leaves out ──

    private static readonly ResourceDriftIgnore Capacity = new("aws_autoscaling_group", null, ["desired_capacity"]);

    // Why: an attribute something else is meant to change — an autoscaler's desired capacity — read as drift on every
    // check, and a blueprint cannot add ignore_changes to a module it does not own. Not counted, it is still shown with
    // its rule, so a reader sees the value move and why it is not drift.
    [TestMethod]
    public void AnAttributeARuleLeavesOut_IsShownAndNotCounted_SoAResourceChangedOnlyThereIsUnchanged()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_autoscaling_group.web", "type": "aws_autoscaling_group", "change": { "actions": ["update"],
              "before": { "name": "web", "desired_capacity": 2 },
              "after":  { "name": "web", "desired_capacity": 5 } } }
            """);

        // When
        var found = TerraformDriftReader.Of(plan, [Capacity])!;

        // Then
        Assert.IsEmpty(found.Drifted);
        var unchanged = found.Unchanged!.Single();
        Assert.AreEqual("""{"desired_capacity":2,"name":"web"}""", unchanged.Before);
        Assert.AreEqual("""{"desired_capacity":5,"name":"web"}""", unchanged.Values);
        Assert.AreEqual(new LeftOutChange("desired_capacity", "every aws_autoscaling_group"), unchanged.LeftOut!.Single());
    }

    // Why: a database's latest_restorable_time moves forward on its own every few minutes, and every check reported the
    // database drifted though no apply could change it back. The provider's schema says it is read only, in every module.
    [TestMethod]
    public void AReadOnlyAttribute_IsShownAndNotCounted_SaidAsReadOnly()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_db_instance.this", "type": "aws_db_instance", "change": { "actions": ["update"],
              "before": { "identifier": "orders", "latest_restorable_time": "2026-12-06T20:54:31Z" },
              "after":  { "identifier": "orders", "latest_restorable_time": "2026-12-06T21:00:08Z" } } }
            """);
        Dictionary<string, IReadOnlyList<string>> readOnly = new() { ["aws_db_instance"] = ["latest_restorable_time"] };

        // When
        var found = TerraformDriftReader.Of(plan, readOnly: readOnly)!;

        // Then
        Assert.IsEmpty(found.Drifted);
        Assert.AreEqual(
            new LeftOutChange("latest_restorable_time", "every aws_db_instance", ReadOnly: true),
            found.Unchanged!.Single().LeftOut!.Single());
    }

    // Why: a read-only attribute that moved beside a real change must not hide it: the resource is still drifted, at the
    // attribute somebody changed.
    [TestMethod]
    public void AReadOnlyAttribute_BesideAChangedOne_LeavesTheResourceDriftedAtTheOther()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_db_instance.this", "type": "aws_db_instance", "change": { "actions": ["update"],
              "before": { "instance_class": "db.t4g.micro", "latest_restorable_time": "2026-12-06T20:54:31Z" },
              "after":  { "instance_class": "db.t4g.small", "latest_restorable_time": "2026-12-06T21:00:08Z" } } }
            """);
        Dictionary<string, IReadOnlyList<string>> readOnly = new() { ["aws_db_instance"] = ["latest_restorable_time"] };

        // When
        var resource = TerraformDriftReader.Of(plan, readOnly: readOnly)!.Drifted.Single();

        // Then
        Assert.AreSequenceEqual(["instance_class"], resource.Attributes.ToList());
        Assert.IsTrue(resource.LeftOut!.Single().ReadOnly);
    }

    // Why: an attribute both a rule and the schema leave out is the blueprint's decision, so the report names the rule.
    [TestMethod]
    public void AnAttributeARuleAlsoLeavesOut_IsNamedWithTheRule()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_autoscaling_group.web", "type": "aws_autoscaling_group", "change": { "actions": ["update"],
              "before": { "desired_capacity": 2 }, "after": { "desired_capacity": 5 } } }
            """);
        Dictionary<string, IReadOnlyList<string>> readOnly = new() { ["aws_autoscaling_group"] = ["desired_capacity"] };

        // When
        var left = TerraformDriftReader.Of(plan, [Capacity], readOnly)!.Unchanged!.Single().LeftOut!.Single();

        // Then
        Assert.AreEqual(new LeftOutChange("desired_capacity", "every aws_autoscaling_group"), left);
    }

    // Why: a rule leaves out what it names and nothing else: one key of a map left out keeps every other key counted, and
    // the key it names is said apart, so what changed is still drift and the rest is explained.
    [TestMethod]
    public void AMapKeyARuleLeavesOut_LeavesTheRestOfTheMapCounted()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_s3_bucket.logs", "type": "aws_s3_bucket", "change": { "actions": ["update"],
              "before": { "tags_all": { "team": "a", "env": "dev" } },
              "after":  { "tags_all": { "team": "b", "env": "prod" } } } }
            """);
        ResourceDriftIgnore team = new("aws_s3_bucket", null, ["tags_all[\"team\"]"]);

        // When
        var resource = TerraformDriftReader.Of(plan, [team])!.Drifted.Single();

        // Then
        Assert.AreSequenceEqual(["tags_all"], resource.Attributes.ToList());
        Assert.AreEqual(new LeftOutChange("tags_all[\"team\"]", "every aws_s3_bucket"), resource.LeftOut!.Single());
        Assert.Contains("\"team\":\"b\"", resource.After!);
    }

    // Why: an attribute that only moved between null and an empty list is what Terraform reports, so it is drift until
    // the blueprint version says it is not. Treated as no change by the reader, a list a module meant to be empty could
    // be filled outside it and never be found; the sample's cache reads unchanged only through its version's rule.
    [TestMethod]
    public void NullThenAnEmptyList_IsDrift_UnlessARuleLeavesItOut()
    {
        // Given
        var plan = Plan("""
            { "address": "aws_elasticache_replication_group.this", "type": "aws_elasticache_replication_group",
              "change": { "actions": ["update"],
              "before": { "user_group_ids": null }, "after": { "user_group_ids": [] } } }
            """);

        // When
        var counted = TerraformDriftReader.Of(plan)!;
        var leftOut = TerraformDriftReader.Of(plan, [new ResourceDriftIgnore("aws_elasticache_replication_group", null, ["user_group_ids"])])!;

        // Then
        Assert.AreSequenceEqual(["user_group_ids"], counted.Drifted.Single().Attributes.ToList());
        Assert.IsEmpty(leftOut.Drifted);
        Assert.AreEqual("user_group_ids", leftOut.Unchanged!.Single().LeftOut!.Single().Path);
    }

    // Why: an address is copied from the report, with its keys; written without a key it is meant for each instance, as
    // -target takes it. Matched only exactly, a rule for a counted resource would cover one instance and miss the rest.
    [TestMethod]
    public void AnAddressWithoutItsKey_CoversEachInstance_AndOneWithItsKeyOnlyThatOne()
    {
        var each = new ResourceDriftIgnore("aws_autoscaling_group", "module.app.aws_autoscaling_group.web", ["desired_capacity"]);
        var one = new ResourceDriftIgnore("aws_autoscaling_group", "aws_autoscaling_group.web[0]", ["desired_capacity"]);

        Assert.IsTrue(each.Covers("aws_autoscaling_group", "module.app[\"eu.west\"].aws_autoscaling_group.web[1]"));
        Assert.IsFalse(each.Covers("aws_autoscaling_group", "aws_autoscaling_group.web"));
        Assert.IsTrue(one.Covers("aws_autoscaling_group", "aws_autoscaling_group.web[0]"));
        Assert.IsFalse(one.Covers("aws_autoscaling_group", "aws_autoscaling_group.web[1]"));
        Assert.IsTrue(Capacity.Covers("aws_autoscaling_group", "module.a.module.b.aws_autoscaling_group.x"));
        Assert.IsFalse(Capacity.Covers("aws_launch_template", "aws_launch_template.web"));
    }
}
