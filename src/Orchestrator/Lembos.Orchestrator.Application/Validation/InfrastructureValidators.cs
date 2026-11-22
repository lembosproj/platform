using FluentValidation;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Validation;

public sealed class CreateBlueprintCommandValidator : AbstractValidator<CreateBlueprintCommand>
{
    public CreateBlueprintCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.Type).NotEmpty();
        RuleFor(command => command.ToolType).NotEmpty();
    }
}

public sealed class RenameBlueprintCommandValidator : AbstractValidator<RenameBlueprintCommand>
{
    public RenameBlueprintCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

public sealed class DraftBlueprintVersionCommandValidator : AbstractValidator<DraftBlueprintVersionCommand>
{
    public DraftBlueprintVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
        RuleFor(command => command.CopyFromVersionId!.Value).RequiredId().When(command => command.CopyFromVersionId is not null);
        RuleFor(command => command.Description).MaximumLength(4000);
    }
}

public sealed class RenameBlueprintDraftVersionCommandValidator : AbstractValidator<RenameBlueprintDraftVersionCommand>
{
    public RenameBlueprintDraftVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
    }
}

public sealed class UpdateBlueprintDraftNotesCommandValidator : AbstractValidator<UpdateBlueprintDraftNotesCommand>
{
    public UpdateBlueprintDraftNotesCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Description).MaximumLength(4000);
    }
}

public sealed class UpdateBlueprintDraftToolCommandValidator
    : AbstractValidator<UpdateBlueprintDraftToolCommand>
{
    public UpdateBlueprintDraftToolCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Tool!.Type).NotEmpty().When(command => command.Tool is not null);
    }
}

public sealed class SetBlueprintDraftDriftIgnoresCommandValidator : AbstractValidator<SetBlueprintDraftDriftIgnoresCommand>
{
    public SetBlueprintDraftDriftIgnoresCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Ignores).NotNull();
        RuleFor(command => command.Ignores.Objects)
            .Must(ignores => ignores is null || ignores.Count <= ObjectDriftIgnore.MaxRules)
            .WithMessage($"A chart leaves out at most {ObjectDriftIgnore.MaxRules} rules' worth of fields.")
            .When(command => command.Ignores is not null);
        RuleForEach(command => command.Ignores.Objects).ChildRules(ignore =>
        {
            ignore.RuleFor(rule => rule.Kind).NotEmpty().MaximumLength(63);
            ignore.RuleFor(rule => rule.Name).MaximumLength(253);
            ignore.RuleFor(rule => rule.Paths)
                .NotEmpty().WithMessage("Name at least one field to leave out.")
                .Must(paths => paths is null || paths.Count <= ObjectDriftIgnore.MaxPaths)
                .WithMessage($"A rule names at most {ObjectDriftIgnore.MaxPaths} fields.");
        }).When(command => command.Ignores?.Objects is not null);
        RuleFor(command => command.Ignores.Resources)
            .Must(ignores => ignores is null || ignores.Count <= ResourceDriftIgnore.MaxRules)
            .WithMessage($"A module leaves out at most {ResourceDriftIgnore.MaxRules} rules' worth of attributes.")
            .When(command => command.Ignores is not null);
        RuleForEach(command => command.Ignores.Resources).ChildRules(ignore =>
        {
            ignore.RuleFor(rule => rule.Type).NotEmpty().MaximumLength(128);
            ignore.RuleFor(rule => rule.Address).MaximumLength(512);
            ignore.RuleFor(rule => rule.Attributes)
                .NotEmpty().WithMessage("Name at least one attribute to leave out.")
                .Must(attributes => attributes is null || attributes.Count <= ResourceDriftIgnore.MaxAttributes)
                .WithMessage($"A rule names at most {ResourceDriftIgnore.MaxAttributes} attributes.");
        }).When(command => command.Ignores?.Resources is not null);
    }
}

/// <summary>Checks each member's fields by their length. The mapping checks which member is set.</summary>
public sealed class BlueprintArtifactSourceInputValidator : AbstractValidator<BlueprintArtifactSourceInput>
{
    public BlueprintArtifactSourceInputValidator()
    {
        When(input => input.Git is not null, () =>
        {
            RuleFor(input => input.Git!.Url).NotEmpty().MaximumLength(2048);
            RuleFor(input => input.Git!.Ref).NotEmpty().MaximumLength(256);
            RuleFor(input => input.Git!.Path).MaximumLength(1024);
            RuleFor(input => input.Git!.Digest).MaximumLength(256);
        });
        When(input => input.Oci is not null, () =>
        {
            RuleFor(input => input.Oci!.Registry).NotEmpty().MaximumLength(2048);
            RuleFor(input => input.Oci!.Package).NotEmpty().MaximumLength(512);
            RuleFor(input => input.Oci!.Tag).NotEmpty().MaximumLength(256);
            RuleFor(input => input.Oci!.Path).MaximumLength(1024);
            RuleFor(input => input.Oci!.Digest).MaximumLength(256);
        });
    }
}

public sealed class ProposeBlueprintDraftSourceCommandValidator : AbstractValidator<ProposeBlueprintDraftSourceCommand>
{
    public ProposeBlueprintDraftSourceCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Source).NotNull().SetValidator(new BlueprintArtifactSourceInputValidator());
    }
}

public sealed class SaveBlueprintDraftSourceUncheckedCommandValidator
    : AbstractValidator<SaveBlueprintDraftSourceUncheckedCommand>
{
    public SaveBlueprintDraftSourceUncheckedCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Source).NotNull().SetValidator(new BlueprintArtifactSourceInputValidator());
    }
}

public sealed class RecordBlueprintDraftSourceCheckCommandValidator
    : AbstractValidator<RecordBlueprintDraftSourceCheckCommand>
{
    public RecordBlueprintDraftSourceCheckCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Source).NotNull();
        RuleFor(command => command.Status).NotEmpty();
        RuleFor(command => command.ResolvedDigest)
            .NotEmpty()
            .When(command => string.Equals(command.Status, "Available", StringComparison.OrdinalIgnoreCase))
            .WithMessage("'{PropertyName}' is required when reporting a source as Available.");
    }
}

public sealed class UpdateBlueprintDraftCompositionCommandValidator
    : AbstractValidator<UpdateBlueprintDraftCompositionCommand>
{
    public UpdateBlueprintDraftCompositionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

public sealed class AddInputDefinitionCommandValidator : AbstractValidator<AddInputDefinitionCommand>
{
    public AddInputDefinitionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(256);
        RuleFor(command => command.Description).MaximumLength(4000);
        RuleForEach(command => command.Limits).ChildRules(limit =>
        {
            limit.RuleFor(each => each.Path).NotNull().MaximumLength(1024);
            limit.RuleFor(each => each.Keyword).NotEmpty();
            limit.RuleFor(each => each.Value).NotEmpty().MaximumLength(8000);
        });
    }
}

public sealed class UpdateInputDefinitionCommandValidator : AbstractValidator<UpdateInputDefinitionCommand>
{
    public UpdateInputDefinitionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.InputName).NotEmpty().MaximumLength(256);
        RuleFor(command => command.Name).NotEmpty().MaximumLength(256);
        RuleFor(command => command.Description).MaximumLength(4000);
        RuleForEach(command => command.Limits).ChildRules(limit =>
        {
            limit.RuleFor(each => each.Path).NotNull().MaximumLength(1024);
            limit.RuleFor(each => each.Keyword).NotEmpty();
            limit.RuleFor(each => each.Value).NotEmpty().MaximumLength(8000);
        });
    }
}

public sealed class RemoveInputDefinitionsCommandValidator : AbstractValidator<RemoveInputDefinitionsCommand>
{
    public RemoveInputDefinitionsCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.InputNames).NotEmpty();
    }
}

public sealed class AddOutputDefinitionCommandValidator : AbstractValidator<AddOutputDefinitionCommand>
{
    public AddOutputDefinitionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(256);
        RuleFor(command => command.Description).MaximumLength(4000);
    }
}

public sealed class UpdateOutputDefinitionCommandValidator : AbstractValidator<UpdateOutputDefinitionCommand>
{
    public UpdateOutputDefinitionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.OutputName).NotEmpty().MaximumLength(256);
        RuleFor(command => command.Name).NotEmpty().MaximumLength(256);
        RuleFor(command => command.Description).MaximumLength(4000);
    }
}

public sealed class RemoveOutputDefinitionCommandValidator : AbstractValidator<RemoveOutputDefinitionCommand>
{
    public RemoveOutputDefinitionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.OutputName).NotEmpty().MaximumLength(256);
    }
}

public sealed class SetBlueprintDraftRunsOnCommandValidator
    : AbstractValidator<SetBlueprintDraftRunsOnCommand>
{
    public SetBlueprintDraftRunsOnCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.RunsOn).NotNull();
        RuleForEach(command => command.RunsOn).NotEmpty();
    }
}

public sealed class SetOutputFallbackCommandValidator : AbstractValidator<SetOutputFallbackCommand>
{
    public SetOutputFallbackCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(256);
        RuleFor(command => command.Fallback).NotEmpty().MaximumLength(4000);
    }
}

public sealed class RemoveOutputFallbackCommandValidator : AbstractValidator<RemoveOutputFallbackCommand>
{
    public RemoveOutputFallbackCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(256);
    }
}

public sealed class RecordSourceInterfaceCommandValidator : AbstractValidator<RecordSourceInterfaceCommand>
{
    /// <summary>
    /// The most values in one batch. A chart's hundreds of values arrive in several batches, never in one request.
    /// </summary>
    public const int MaxBatch = 100;

    public RecordSourceInterfaceCommandValidator()
    {
        RuleFor(command => command.GroupExecutionId).RequiredId();
        RuleFor(command => command.ReadFrom).NotNull().SetValidator(new BlueprintArtifactSourceInputValidator());
        RuleFor(command => command.FetchStatus).NotEmpty().MaximumLength(32);
        RuleFor(command => command.Digest).MaximumLength(256);
        RuleFor(command => command.FetchMessage).MaximumLength(4000);
        RuleFor(command => command.ExpectedInputs).GreaterThanOrEqualTo(0);
        RuleFor(command => command.ExpectedOutputs).GreaterThanOrEqualTo(0);
        RuleFor(command => command.Batches).GreaterThan(0);
        RuleFor(command => command.Batch).GreaterThanOrEqualTo(0).LessThan(command => command.Batches);
        RuleFor(command => command.Inputs!.Count).LessThanOrEqualTo(MaxBatch).When(command => command.Inputs is not null);
        RuleFor(command => command.Outputs!.Count).LessThanOrEqualTo(MaxBatch).When(command => command.Outputs is not null);
        RuleForEach(command => command.Inputs).ChildRules(input => input.RuleFor(value => value.Name).NotEmpty().MaximumLength(256));
        RuleForEach(command => command.Outputs).ChildRules(output => output.RuleFor(value => value.Name).NotEmpty().MaximumLength(256));
        RuleFor(command => command.Unreadable).MaximumLength(4000);
        RuleFor(command => command.Providers!.Count).LessThanOrEqualTo(MaxBatch).When(command => command.Providers is not null);
        RuleForEach(command => command.Providers).ChildRules(provider =>
        {
            provider.RuleFor(value => value.LocalName).NotEmpty().MaximumLength(64);
            provider.RuleFor(value => value.Source).NotEmpty().MaximumLength(256);
            provider.RuleFor(value => value.Alias).MaximumLength(64);
        });
    }
}

public sealed class ImportFromSourceCommandValidator : AbstractValidator<ImportFromSourceCommand>
{
    public ImportFromSourceCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command)
            .Must(command => command.Inputs || command.Outputs)
            .WithMessage("Import inputs, outputs or both.");
    }
}

public sealed class SetBlueprintDraftDimensionCommandValidator : AbstractValidator<SetBlueprintDraftDimensionCommand>
{
    public SetBlueprintDraftDimensionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(63);
        RuleFor(command => command.Description).MaximumLength(1000);
    }
}

public sealed class RemoveBlueprintDraftDimensionCommandValidator : AbstractValidator<RemoveBlueprintDraftDimensionCommand>
{
    public RemoveBlueprintDraftDimensionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(63);
    }
}

public sealed class DiscardBlueprintDraftVersionCommandValidator
    : AbstractValidator<DiscardBlueprintDraftVersionCommand>
{
    public DiscardBlueprintDraftVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        // No reason, and that is the difference from withdrawing. A withdrawal reason is what an
        // operator reads when a version they pinned stops being offered; nothing can have pinned a
        // draft, so there is nobody to explain it to.
    }
}

public sealed class DeprecateBlueprintVersionCommandValidator : AbstractValidator<DeprecateBlueprintVersionCommand>
{
    public DeprecateBlueprintVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        // A reason is required because it is what an operator reads when a pinned version stops being
        // offered; "deprecated" with no explanation is indistinguishable from a mistake.
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class WithdrawBlueprintVersionCommandValidator : AbstractValidator<WithdrawBlueprintVersionCommand>
{
    public WithdrawBlueprintVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class RecordBlueprintVersionAvailabilityCommandValidator
    : AbstractValidator<RecordBlueprintVersionAvailabilityCommand>
{
    public RecordBlueprintVersionAvailabilityCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Status).NotEmpty();

        // Reporting Available without the resolved digest is rejected by the aggregate. Caught here so the
        // prober gets a message naming the missing field rather than a domain exception from three layers
        // down — and because a digest is what makes a later moved-tag detectable at all.
        RuleFor(command => command.ResolvedDigest)
            .NotEmpty()
            .When(command => string.Equals(command.Status, "Available", StringComparison.OrdinalIgnoreCase))
            .WithMessage("'{PropertyName}' is required when reporting a version as Available.");
    }
}

public sealed class ListBlueprintsQueryValidator : AbstractValidator<ListBlueprintsQuery>
{
    public ListBlueprintsQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class ListToolReleasesQueryValidator : AbstractValidator<ListToolReleasesQuery>
{
    public ListToolReleasesQueryValidator() => RuleFor(query => query.Tool).NotEmpty();
}

public sealed class PublishArtifactCommandValidator : AbstractValidator<PublishArtifactCommand>
{
    public PublishArtifactCommandValidator()
    {
        RuleFor(command => command.ComponentId).RequiredId();
        RuleFor(command => command.OwnerId!.Value).RequiredId().When(command => command.OwnerId is not null);
        RuleFor(command => command.Repository).NotEmpty().MaximumLength(512);
        // The digest is the artifact's identity, so its shape is checked rather than trusted: a tag
        // accidentally sent here would make "the same artifact" mean whatever the tag points at today.
        RuleFor(command => command.Digest)
            .NotEmpty()
            .MaximumLength(256)
            .Matches("^[a-z0-9]+:[a-f0-9]{32,}$")
            .WithMessage("'{PropertyName}' must be a content digest such as 'sha256:<hex>'.");
        RuleFor(command => command.Provenance).NotNull();
        RuleFor(command => command.Provenance.SourceRepository).NotEmpty().When(c => c.Provenance is not null);
        RuleFor(command => command.Provenance.SourceCommit).NotEmpty().When(c => c.Provenance is not null);
    }
}

public sealed class QuarantineArtifactCommandValidator : AbstractValidator<QuarantineArtifactCommand>
{
    public QuarantineArtifactCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class ListArtifactsQueryValidator : AbstractValidator<ListArtifactsQuery>
{
    public ListArtifactsQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class ListDeployableArtifactsQueryValidator : AbstractValidator<ListDeployableArtifactsQuery>
{
    public ListDeployableArtifactsQueryValidator()
    {
        RuleFor(query => query.ComponentId).RequiredId();
        RuleFor(query => query.Limit).InclusiveBetween(1, Common.Paging.MaxPageSize);
    }
}

public sealed class RegisterExecutionTargetCommandValidator
    : AbstractValidator<RegisterExecutionTargetCommand>
{
    public RegisterExecutionTargetCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.Connection).NotNull().SetValidator(new ExecutionTargetConnectionInputValidator());
        RuleFor(command => command.Credential).NotNull();
        RuleFor(command => command.Credential.Existing)
            .Must(id => id != Guid.Empty)
            .When(command => command.Credential?.Existing is not null)
            .WithMessage("Choose the credential the target authenticates with, or give a new one.");

        // Shape only. Whether the credential suits the type, and reaches the owner, are the domain's rules — they need
        // to hold wherever a target is created, including from a seed that never passes through a validator.
        When(command => command.Credential?.New is not null, () =>
        {
            RuleFor(command => command.Credential.New!.Name).QualifiedName();
            RuleFor(command => command.Credential.New!.Credential).NotNull().SetValidator(new CredentialInputValidator());
        });
    }
}

public sealed class UpdateExecutionTargetConnectionCommandValidator
    : AbstractValidator<UpdateExecutionTargetConnectionCommand>
{
    public UpdateExecutionTargetConnectionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Connection).NotNull().SetValidator(new ExecutionTargetConnectionInputValidator());
    }
}

/// <summary>Checks each member's fields by their length. The mapping checks which member is set.</summary>
public sealed class ExecutionTargetConnectionInputValidator : AbstractValidator<ExecutionTargetConnectionInput>
{
    public ExecutionTargetConnectionInputValidator()
    {
        When(input => input.AwsAccount is not null, () =>
        {
            RuleFor(input => input.AwsAccount!.AccountId).MaximumLength(64);
            RuleFor(input => input.AwsAccount!.Partition).MaximumLength(253);
            RuleFor(input => input.AwsAccount!.EmulatorUrl).MaximumLength(512);
            When(input => input.AwsAccount!.StateBucket is not null, () =>
            {
                RuleFor(input => input.AwsAccount!.StateBucket!.BucketName).NotEmpty().MaximumLength(256);
                RuleFor(input => input.AwsAccount!.StateBucket!.Region).NotEmpty().MaximumLength(64);
            });
        });
        When(input => input.KubernetesCluster is not null, () =>
        {
            RuleFor(input => input.KubernetesCluster!.ServerUrl).MaximumLength(512);
            RuleFor(input => input.KubernetesCluster!.CertificateAuthority).MaximumLength(CredentialLimits.SecretLength);
        });
    }
}

public sealed class ChangeExecutionTargetCredentialCommandValidator
    : AbstractValidator<ChangeExecutionTargetCredentialCommand>
{
    public ChangeExecutionTargetCredentialCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.CredentialId).RequiredId();
    }
}

public sealed class RecordExecutionTargetVerificationCommandValidator
    : AbstractValidator<RecordExecutionTargetVerificationCommand>
{
    public RecordExecutionTargetVerificationCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Status).NotEmpty().MaximumLength(64);
    }
}

public sealed class RenameExecutionTargetCommandValidator : AbstractValidator<RenameExecutionTargetCommand>
{
    public RenameExecutionTargetCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

public sealed class ListExecutionTargetsQueryValidator : AbstractValidator<ListExecutionTargetsQuery>
{
    public ListExecutionTargetsQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class RequestExecutionTargetCheckCommandValidator : AbstractValidator<RequestExecutionTargetCheckCommand>
{
    public RequestExecutionTargetCheckCommandValidator() => RuleFor(command => command.Id).RequiredId();
}

public sealed class RequestBlueprintVersionCheckCommandValidator : AbstractValidator<RequestBlueprintVersionCheckCommand>
{
    public RequestBlueprintVersionCheckCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

// ── Credentials ──
//
// Shape only. Whether a prefix is a URL the credential can be presented to, and whether a type needs a secret, are the
// aggregate's rules, because they have to hold however the credential is written.

file static class CredentialLimits
{
    /// <summary>Room for a kubeconfig that embeds its certificates, the largest secret a credential holds.</summary>
    internal const int SecretLength = 65536;
}

public sealed class RegisterCredentialCommandValidator : AbstractValidator<RegisterCredentialCommand>
{
    public RegisterCredentialCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.Credential).NotNull().SetValidator(new CredentialInputValidator());
        RuleFor(command => command.SourceType).NotEmpty().MaximumLength(32)
            .When(command => command.UrlPrefixes is { Count: > 0 });
        RuleForEach(command => command.UrlPrefixes).NotEmpty().MaximumLength(2048);
    }
}

/// <summary>Checks each member's fields by their length. The mapping checks which member is set.</summary>
public sealed class CredentialInputValidator : AbstractValidator<CredentialInput>
{
    public CredentialInputValidator()
    {
        When(input => input.HttpsToken is not null, () =>
        {
            RuleFor(input => input.HttpsToken!.Username).MaximumLength(256);
            RuleFor(input => input.HttpsToken!.Url).MaximumLength(512);
            RuleFor(input => input.HttpsToken!.Token).MaximumLength(CredentialLimits.SecretLength);
        });
        When(input => input.SshKey is not null, () =>
        {
            RuleFor(input => input.SshKey!.Host).MaximumLength(256);
            RuleFor(input => input.SshKey!.HostKeyFingerprint).MaximumLength(128);
            RuleFor(input => input.SshKey!.User).MaximumLength(256);
            RuleFor(input => input.SshKey!.PrivateKey).MaximumLength(CredentialLimits.SecretLength);
            RuleFor(input => input.SshKey!.Passphrase).MaximumLength(1024);
        });
        When(input => input.GitHubApp is not null, () =>
        {
            RuleFor(input => input.GitHubApp!.AppId).MaximumLength(64);
            RuleFor(input => input.GitHubApp!.ApiUrl).MaximumLength(512);
            RuleFor(input => input.GitHubApp!.PrivateKey).MaximumLength(CredentialLimits.SecretLength);
        });
        When(input => input.AwsAccessKey is not null, () =>
        {
            RuleFor(input => input.AwsAccessKey!.AccessKeyId).MaximumLength(256);
            RuleFor(input => input.AwsAccessKey!.SecretAccessKey).MaximumLength(CredentialLimits.SecretLength);
            RuleFor(input => input.AwsAccessKey!.Partition).MaximumLength(253);
            RuleFor(input => input.AwsAccessKey!.EmulatorUrl).MaximumLength(512);
        });
        When(input => input.AwsRole is not null, () =>
        {
            RuleFor(input => input.AwsRole!.RoleArn).MaximumLength(2048);
            RuleFor(input => input.AwsRole!.ExternalId).MaximumLength(1224);
            RuleFor(input => input.AwsRole!.EmulatorUrl).MaximumLength(512);
        });
        When(input => input.AwsAmbient is not null, () =>
        {
            RuleFor(input => input.AwsAmbient!.Partition).MaximumLength(253);
            RuleFor(input => input.AwsAmbient!.EmulatorUrl).MaximumLength(512);
        });
        When(input => input.KubeConfig is not null, () =>
            RuleFor(input => input.KubeConfig!.Kubeconfig).MaximumLength(CredentialLimits.SecretLength));
        When(input => input.KubeToken is not null, () =>
        {
            RuleFor(input => input.KubeToken!.ServerUrl).MaximumLength(512);
            RuleFor(input => input.KubeToken!.Token).MaximumLength(CredentialLimits.SecretLength);
            RuleFor(input => input.KubeToken!.CertificateAuthority).MaximumLength(CredentialLimits.SecretLength);
        });
        When(input => input.KubeClientCertificate is not null, () =>
        {
            RuleFor(input => input.KubeClientCertificate!.Certificate).MaximumLength(CredentialLimits.SecretLength);
            RuleFor(input => input.KubeClientCertificate!.ServerUrl).MaximumLength(512);
            RuleFor(input => input.KubeClientCertificate!.PrivateKey).MaximumLength(CredentialLimits.SecretLength);
            RuleFor(input => input.KubeClientCertificate!.CertificateAuthority)
                .MaximumLength(CredentialLimits.SecretLength);
        });
    }
}

public sealed class RenameCredentialCommandValidator : AbstractValidator<RenameCredentialCommand>
{
    public RenameCredentialCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

public sealed class RotateCredentialCommandValidator : AbstractValidator<RotateCredentialCommand>
{
    public RotateCredentialCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Credential).NotNull().SetValidator(new CredentialInputValidator());
    }
}

public sealed class ReplaceCredentialSourceAccessCommandValidator
    : AbstractValidator<ReplaceCredentialSourceAccessCommand>
{
    public ReplaceCredentialSourceAccessCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.SourceType).NotEmpty().MaximumLength(32);
        RuleFor(command => command.UrlPrefixes).NotNull();
        RuleForEach(command => command.UrlPrefixes).NotEmpty().MaximumLength(2048);
    }
}

public sealed class ChangeCredentialOwnerCommandValidator : AbstractValidator<ChangeCredentialOwnerCommand>
{
    public ChangeCredentialOwnerCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.OwnerId).RequiredId();
    }
}

public sealed class RemoveCredentialCommandValidator : AbstractValidator<RemoveCredentialCommand>
{
    public RemoveCredentialCommandValidator() => RuleFor(command => command.Id).RequiredId();
}

public sealed class IssueSourceCredentialCommandValidator : AbstractValidator<IssueSourceCredentialCommand>
{
    public IssueSourceCredentialCommandValidator() => RuleFor(command => command.BlueprintVersionId).RequiredId();
}

public sealed class IssueDirectoryCredentialCommandValidator : AbstractValidator<IssueDirectoryCredentialCommand>
{
    public IssueDirectoryCredentialCommandValidator() => RuleFor(command => command.Organization).MaximumLength(100);
}

public sealed class IssueChatCredentialCommandValidator : AbstractValidator<IssueChatCredentialCommand>
{
    public IssueChatCredentialCommandValidator() => RuleFor(command => command.Channel).NotEmpty().MaximumLength(16);
}

public sealed class IssueWebhookSigningKeyCommandValidator : AbstractValidator<IssueWebhookSigningKeyCommand>
{
    public IssueWebhookSigningKeyCommandValidator() => RuleFor(command => command.WebhookId).RequiredId();
}

public sealed class RequestCredentialCheckCommandValidator : AbstractValidator<RequestCredentialCheckCommand>
{
    public RequestCredentialCheckCommandValidator() => RuleFor(command => command.Id).RequiredId();
}

public sealed class RecordDirectoryReadCommandValidator : AbstractValidator<RecordDirectoryReadCommand>
{
    public RecordDirectoryReadCommandValidator()
    {
        RuleFor(command => command.Status).NotEmpty().MaximumLength(64);
        RuleFor(command => command.Message).MaximumLength(2000);
        RuleFor(command => command.RosterSize).GreaterThanOrEqualTo(0);
    }
}

public sealed class RecordCredentialVerificationCommandValidator
    : AbstractValidator<RecordCredentialVerificationCommand>
{
    public RecordCredentialVerificationCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Purpose).NotEmpty().MaximumLength(64);
        RuleFor(command => command.Status).NotEmpty().MaximumLength(64);
        RuleFor(command => command.SourceType).MaximumLength(32);
    }
}

public sealed class IssueCredentialForCheckCommandValidator : AbstractValidator<IssueCredentialForCheckCommand>
{
    public IssueCredentialForCheckCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Purpose).NotEmpty().MaximumLength(64);
    }
}

public sealed class ListCredentialsQueryValidator : AbstractValidator<ListCredentialsQuery>
{
    public ListCredentialsQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class GetValueVocabularyQueryValidator : AbstractValidator<GetValueVocabularyQuery>
{
    public GetValueVocabularyQueryValidator()
    {
        RuleFor(query => query.BlueprintType).NotEmpty();
    }
}

public sealed class GetTargetGenerationVocabularyQueryValidator : AbstractValidator<GetTargetGenerationVocabularyQuery>
{
    public GetTargetGenerationVocabularyQueryValidator()
    {
        RuleFor(query => query.VersionId).RequiredId();
        RuleFor(query => query.Level).NotEmpty();
    }
}

public sealed class IssueCredentialForIdentityCheckCommandValidator : AbstractValidator<IssueCredentialForIdentityCheckCommand>
{
    public IssueCredentialForIdentityCheckCommandValidator() => RuleFor(command => command.Id).RequiredId();
}

public sealed class RecordCredentialIdentityCheckCommandValidator : AbstractValidator<RecordCredentialIdentityCheckCommand>
{
    public RecordCredentialIdentityCheckCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Status).NotEmpty().MaximumLength(32);
        RuleFor(command => command.Message).MaximumLength(2000);
        RuleFor(command => command.AuthenticatedAs).MaximumLength(512);
    }
}
