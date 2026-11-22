using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows.Inspection;

namespace Lembos.Platform.Worker.Tests.Workflows.Inspection;

/// <summary>
/// A Terraform or OpenTofu module's variables and outputs, read without evaluating anything (ADR018).
/// </summary>
[TestClass]
public class TerraformInterfaceTests
{
    private string _directory = null!;

    [TestInitialize]
    public void Setup() => _directory = System.IO.Directory.CreateTempSubdirectory("lembos-tf-").FullName;

    [TestCleanup]
    public void Cleanup() => System.IO.Directory.Delete(_directory, recursive: true);

    private SourceInterfaceReading Read(params (string File, string Text)[] files) =>
        ReadAs(BlueprintToolType.Terraform, files);

    private SourceInterfaceReading ReadAs(BlueprintToolType tool, params (string File, string Text)[] files)
    {
        foreach (var (file, text) in files)
            File.WriteAllText(Path.Combine(_directory, file), text);

        return TerraformInterface.Read(_directory, tool);
    }

    // Why: a module's interface is what the author would otherwise retype — a variable read wrong is a row imported
    // wrong, and its type is what every value is checked against.
    [TestMethod]
    public void Variables_AreReadWithTheirTypesDefaultsAndDescriptions()
    {
        // When
        var reading = Read(("variables.tf", """
            variable "name" {
              type        = string
              description = "What the cluster is called."
            }

            variable "node_count" {
              type    = number
              default = 3
            }

            variable "tags" {
              type    = map(string)
              default = { managed-by = "lembos" }
            }

            variable "zones" {
              type    = list(string)
              default = ["a", "b"]
            }

            variable "enabled" {
              default = true
            }
            """));

        // Then
        Assert.AreSequenceEqual(["name", "node_count", "tags", "zones", "enabled"], reading.Inputs.Select(input => input.Name).ToList());

        var name = reading.Inputs[0];
        Assert.IsTrue(name.Required);
        Assert.AreEqual("""{"type":"string"}""", name.TypeSchema);
        Assert.AreEqual("What the cluster is called.", name.Description);

        Assert.IsFalse(reading.Inputs[1].Required);
        Assert.AreEqual("3", reading.Inputs[1].Default);
        Assert.AreEqual("""{"type":"object","additionalProperties":{"type":"string"}}""", reading.Inputs[2].TypeSchema);
        Assert.AreEqual("""{"managed-by":"lembos"}""", reading.Inputs[2].Default);
        Assert.AreEqual("""["a","b"]""", reading.Inputs[3].Default);
        Assert.IsNull(reading.Inputs[4].TypeSchema);
        Assert.AreEqual("true", reading.Inputs[4].Default);
        Assert.IsTrue(reading.PublishesOutputs);
    }

    // Why: object types with optional members are how modern modules take structured settings; reading them as
    // "object" would leave every member unbindable and every default unknown.
    [TestMethod]
    public void AnObjectType_NamesItsMembers_OptionalOnesWithTheirDefaults()
    {
        var reading = Read(("main.tf", """
            variable "autoscaling" {
              type = object({
                enabled = bool
                min     = optional(number, 1)
                max     = optional(number)
              })
              default = null
            }
            """));

        var type = JsonNode.Parse(reading.Inputs.Single().TypeSchema!)!;

        Assert.AreEqual("object", type["type"]!.GetValue<string>());
        Assert.AreSequenceEqual(["enabled", "min", "max"], type["properties"]!.AsObject().Select(member => member.Key).ToList(), SequenceOrder.InAnyOrder);
        Assert.AreEqual(1, type["properties"]!["min"]!["default"]!.GetValue<int>());
        Assert.AreSequenceEqual(["enabled"], type["required"]!.AsArray().Select(name => name!.GetValue<string>()).ToList());
        Assert.IsFalse(reading.Inputs.Single().Required);
        Assert.IsNull(reading.Inputs.Single().Default);
    }

    // Why: Terraform drops an attribute an object type does not declare, so a type left open would offer authors a
    // value that silently goes nowhere.
    [TestMethod]
    public void AnObjectType_TakesNothingItDoesNotDeclare()
    {
        var reading = Read(("main.tf", """
            variable "quota" {
              type = object({ pods = number })
            }
            """));

        var type = JsonNode.Parse(reading.Inputs.Single().TypeSchema!)!;

        Assert.IsFalse(type["additionalProperties"]!.GetValue<bool>());
    }

    // Why: a set and a tuple each constrain a value further than "an array" — unique items, one type per position —
    // and the validator can only hold a value to what the type says.
    [TestMethod]
    public void ASetAndATuple_SayWhatTheyConstrain()
    {
        var reading = Read(("main.tf", """
            variable "zones" {
              type = set(string)
            }

            variable "endpoint" {
              type = tuple([string, number])
            }
            """));

        var set = JsonNode.Parse(reading.Inputs[0].TypeSchema!)!;
        var tuple = JsonNode.Parse(reading.Inputs[1].TypeSchema!)!;

        Assert.AreEqual("""{"type":"array","items":{"type":"string"},"uniqueItems":true}""", set.ToJsonString());
        Assert.AreEqual(
            """{"type":"array","prefixItems":[{"type":"string"},{"type":"number"}],"items":false,"minItems":2,"maxItems":2}""",
            tuple.ToJsonString());
    }

    // Why: what JSON Schema has no word for is carried as an annotation rather than lost — an any-typed collection
    // Terraform converts to one element type, and the rules a module's validation blocks enforce at plan.
    [TestMethod]
    public void WhatJsonSchemaCannotSay_IsCarriedAsAnAnnotation()
    {
        var reading = Read(("main.tf", """
            variable "settings" {
              type = map(any)
            }

            variable "cidr" {
              type = string

              validation {
                condition     = can(cidrhost(var.cidr, 0))
                error_message = "Must be a valid CIDR block."
              }
            }
            """));

        var settings = JsonNode.Parse(reading.Inputs[0].TypeSchema!)!;
        var cidr = JsonNode.Parse(reading.Inputs[1].TypeSchema!)!;

        Assert.IsTrue(settings[TerraformTypes.Uniform]!.GetValue<bool>());
        Assert.AreEqual("Must be a valid CIDR block.", cidr[TerraformTypes.Validations]![0]!.GetValue<string>());
        Assert.AreEqual("string", cidr["type"]!.GetValue<string>());
    }

    // Why: everything else in a file — expressions, validations, heredocs, comments — must be stepped over without
    // derailing the blocks that follow it, or one module's style hides half its interface.
    [TestMethod]
    public void WhatIsNotAnInterface_IsSteppedOver()
    {
        var reading = Read(
            ("b-outputs.tf", """
                output "endpoint" {
                  description = <<-EOT
                    Where the cluster answers.
                    Over TLS.
                  EOT
                  value = aws_eks_cluster.this.endpoint
                }

                output "password" {
                  value     = random_password.this.result
                  sensitive = true
                }
                """),
            ("a-variables.tf", """
                # The region the cluster is built in.
                variable "region" {
                  type = string
                  validation {
                    condition     = can(regex("^[a-z]{2}-", var.region))
                    error_message = "A region, like eu-west-1."
                  }
                }

                locals {
                  name = "${var.region}-cluster" /* not an input */
                }

                variable "cidr" {
                  type    = string
                  default = "10.0.0.0/16"
                }
                """));

        Assert.AreSequenceEqual(["region", "cidr"], reading.Inputs.Select(input => input.Name).ToList());
        Assert.AreEqual("\"10.0.0.0/16\"", reading.Inputs[1].Default);
        Assert.AreSequenceEqual(["endpoint", "password"], reading.Outputs.Select(output => output.Name).ToList());
        Assert.AreEqual("Where the cluster answers.\nOver TLS.", reading.Outputs[0].Description);
        Assert.IsFalse(reading.Outputs[0].Sensitive);
        Assert.IsTrue(reading.Outputs[1].Sensitive);
    }

    // Why: OpenTofu reads .tofu files beside .tf ones, and an interface split across both is one interface.
    [TestMethod]
    public void ForOpenTofu_TofuFilesAreReadBesideTfFiles()
    {
        var reading = ReadAs(BlueprintToolType.OpenTofu, ("main.tf", "variable \"a\" {}"), ("extra.tofu", "variable \"b\" {}"));

        Assert.AreSequenceEqual(["a", "b"], reading.Inputs.Select(input => input.Name).ToList(), SequenceOrder.InAnyOrder);
    }

    // Why: OpenTofu reads x.tofu in place of x.tf, so a module can carry what only OpenTofu understands; read both,
    // the interface would offer what OpenTofu never sees.
    [TestMethod]
    public void ForOpenTofu_ATofuFileTakesThePlaceOfTheTfFileOfItsName()
    {
        var reading = ReadAs(BlueprintToolType.OpenTofu,
            ("variables.tf", "variable \"old\" {}"), ("variables.tofu", "variable \"new\" {}"), ("main.tf", "variable \"kept\" {}"));

        Assert.AreSequenceEqual(["kept", "new"], reading.Inputs.Select(input => input.Name).ToList(), SequenceOrder.InAnyOrder);
    }

    // Why: Terraform ignores .tofu files; read for a Terraform module, they would offer inputs its tool never takes.
    [TestMethod]
    public void ForTerraform_TofuFilesAreLeftOut()
    {
        var reading = Read(("main.tf", "variable \"a\" {}"), ("main.tofu", "variable \"b\" {}"));

        Assert.AreSequenceEqual(["a"], reading.Inputs.Select(input => input.Name).ToList());
    }

    // ── The providers it needs (ADR011) ──

    private static IReadOnlyList<string> Keys(SourceInterfaceReading reading) =>
        [.. reading.Providers.Select(provider => provider.Alias is null
            ? $"{provider.LocalName}={provider.Source}"
            : $"{provider.LocalName}.{provider.Alias}={provider.Source}")];

    // Why: what a module asks its caller to pass is what a run's root module must configure. A provider missed here
    // reaches the plan unconfigured, and fails there with an error about credentials nobody gave it.
    [TestMethod]
    public void DeclaredProviders_AreReadWithEveryAliasTheyAskFor()
    {
        // When
        var reading = Read(("versions.tf", """
            terraform {
              required_version = ">= 1.6"

              required_providers {
                aws = {
                  source                = "hashicorp/aws"
                  version               = "~> 5.0"
                  configuration_aliases = [aws.dns, aws.us_east_1]
                }
                cloudflare = {
                  source = "cloudflare/cloudflare"
                }
                random = "~> 3.6"
              }
            }
            """),
            ("main.tf", """
            resource "aws_lb" "this" {}

            resource "aws_route53_record" "this" {
              provider = aws.dns
            }

            resource "cloudflare_record" "this" {}
            """));

        // Then
        Assert.AreSequenceEqual(
            [
                "aws=hashicorp/aws", "aws.dns=hashicorp/aws", "aws.us_east_1=hashicorp/aws",
                "cloudflare=cloudflare/cloudflare", "random=hashicorp/random"
            ],
            Keys(reading));
    }

    // Why: a module configuring a provider in a block of its own cannot be handed one — Terraform refuses to override
    // it — so the reading has to say which those are, or every run of the module would fail at init.
    [TestMethod]
    public void AProviderTheModuleConfiguresItself_IsReadAsItsOwn()
    {
        var reading = Read(("main.tf", """
            terraform {
              required_providers {
                aws        = { source = "hashicorp/aws" }
                kubernetes = { source = "hashicorp/kubernetes" }
              }
            }

            data "aws_eks_cluster_auth" "this" {
              name = var.cluster_name
            }

            provider "kubernetes" {
              host  = var.cluster_endpoint
              token = data.aws_eks_cluster_auth.this.token
            }

            resource "kubernetes_namespace_v1" "this" {}
            """));

        Assert.IsFalse(reading.Providers.Single(provider => provider.LocalName == "aws").ConfiguredByModule);
        Assert.IsTrue(reading.Providers.Single(provider => provider.LocalName == "kubernetes").ConfiguredByModule);
    }

    // Why: a module that takes a provider only by alias needs no default configuration of it, and asking for one
    // would demand a target the module never uses.
    [TestMethod]
    public void AProviderTakenOnlyByAlias_NeedsNoDefaultConfiguration()
    {
        var reading = Read(("main.tf", """
            terraform {
              required_providers {
                aws = {
                  source                = "hashicorp/aws"
                  configuration_aliases = [aws.network]
                }
              }
            }

            resource "aws_vpc_peering_connection" "this" {
              provider = aws.network
            }
            """));

        Assert.AreSequenceEqual(["aws.network=hashicorp/aws"], Keys(reading));
    }

    // Why: a module that declares nothing still needs what its resources use, and Terraform reads an undeclared prefix
    // as hashicorp's provider of that name. Its own terraform_* resources are built in.
    [TestMethod]
    public void AnUndeclaredResourcePrefix_IsTheHashicorpProviderOfThatName()
    {
        var reading = Read(("main.tf", """
            resource "random_id" "suffix" {}

            data "aws_caller_identity" "current" {}

            resource "terraform_data" "marker" {}
            """));

        Assert.AreSequenceEqual(["aws=hashicorp/aws", "random=hashicorp/random"], Keys(reading));
    }

    // Why: a directory with no module in it must say so, rather than record an interface of nothing.
    [TestMethod]
    public void ADirectoryWithNoTfFiles_IsUnreadable()
    {
        Assert.ThrowsExactly<SourceInterfaceException>(() => TerraformInterface.Read(_directory, BlueprintToolType.Terraform));
    }
}
