using FluentValidation;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;

namespace Lembos.Orchestrator.Application.Validation;

// Validators cover what is cheap to check without touching the database: required ids, name shape, and
// paging bounds. Referential existence and closed-set membership stay in the handler and the mapper,
// which is also where a useful message can name what was expected.

public sealed class CreateBusinessDomainCommandValidator : AbstractValidator<CreateBusinessDomainCommand>
{
    public CreateBusinessDomainCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.Type).NotEmpty();
    }
}

public sealed class RenameBusinessDomainCommandValidator : AbstractValidator<RenameBusinessDomainCommand>
{
    public RenameBusinessDomainCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

public sealed class ListBusinessDomainsQueryValidator : AbstractValidator<ListBusinessDomainsQuery>
{
    public ListBusinessDomainsQueryValidator() =>
        this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class CreateSoftwareSystemCommandValidator : AbstractValidator<CreateSoftwareSystemCommand>
{
    public CreateSoftwareSystemCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
    }
}

public sealed class RenameSoftwareSystemCommandValidator : AbstractValidator<RenameSoftwareSystemCommand>
{
    public RenameSoftwareSystemCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

public sealed class ListSoftwareSystemsQueryValidator : AbstractValidator<ListSoftwareSystemsQuery>
{
    public ListSoftwareSystemsQueryValidator() =>
        this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class CreateComponentCommandValidator : AbstractValidator<CreateComponentCommand>
{
    public CreateComponentCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.BlueprintId).RequiredId();
        RuleFor(command => command.SoftwareSystemId).RequiredId();
        RuleFor(command => command.Lifecycle).NotEmpty();
    }
}

public sealed class RenameComponentCommandValidator : AbstractValidator<RenameComponentCommand>
{
    public RenameComponentCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

public sealed class ChangeComponentBlueprintCommandValidator : AbstractValidator<ChangeComponentBlueprintCommand>
{
    public ChangeComponentBlueprintCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.BlueprintId).RequiredId();
    }
}

public sealed class ListComponentsQueryValidator : AbstractValidator<ListComponentsQuery>
{
    public ListComponentsQueryValidator() =>
        this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class CreateApiCommandValidator : AbstractValidator<CreateApiCommand>
{
    public CreateApiCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.Type).NotEmpty();
        RuleFor(command => command.Lifecycle).NotEmpty();
    }
}

public sealed class PublishApiSpecVersionCommandValidator : AbstractValidator<PublishApiSpecVersionCommand>
{
    public PublishApiSpecVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
        // A spec version with neither inline content nor a URL is a version tag pointing at nothing,
        // which would let a consumer "integrate against v2" with no contract to read.
        RuleFor(command => command)
            .Must(command => !string.IsNullOrWhiteSpace(command.Content) || !string.IsNullOrWhiteSpace(command.Url))
            .WithName("Content")
            .WithMessage("A spec version requires either inline content or a URL.");
    }
}

public sealed class PublishApiSpecDraftVersionCommandValidator : AbstractValidator<PublishApiSpecDraftVersionCommand>
{
    public PublishApiSpecDraftVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
    }
}

public sealed class DraftApiSpecVersionCommandValidator : AbstractValidator<DraftApiSpecVersionCommand>
{
    public DraftApiSpecVersionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
        RuleFor(command => command.Description).MaximumLength(2000);
    }
}

// ── A specification draft, section by section ──

public sealed class SetApiSpecDraftDocumentCommandValidator : AbstractValidator<SetApiSpecDraftDocumentCommand>
{
    public SetApiSpecDraftDocumentCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        // Same rule as publishing: content and URL are two carriers of one thing, and a section emptied of both
        // leaves a tag pointing at nothing a consumer could read.
        RuleFor(command => command)
            .Must(command => !string.IsNullOrWhiteSpace(command.Content) || !string.IsNullOrWhiteSpace(command.Url))
            .WithName("Content")
            .WithMessage("A spec version requires either inline content or a URL.");
    }
}

public sealed class SetApiSpecDraftNotesCommandValidator : AbstractValidator<SetApiSpecDraftNotesCommand>
{
    public SetApiSpecDraftNotesCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.Description).MaximumLength(2000);
    }
}

public sealed class RenameApiSpecDraftCommandValidator : AbstractValidator<RenameApiSpecDraftCommand>
{
    public RenameApiSpecDraftCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
        RuleFor(command => command.VersionTag).NotEmpty().MaximumLength(64);
    }
}

public sealed class DiscardApiSpecDraftCommandValidator : AbstractValidator<DiscardApiSpecDraftCommand>
{
    public DiscardApiSpecDraftCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.VersionId).RequiredId();
    }
}

public sealed class ListApisQueryValidator : AbstractValidator<ListApisQuery>
{
    public ListApisQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class CreateResourceCommandValidator : AbstractValidator<CreateResourceCommand>
{
    public CreateResourceCommandValidator()
    {
        RuleFor(command => command.Name).QualifiedName();
        RuleFor(command => command.OwnerId).RequiredId();
        RuleFor(command => command.BlueprintId).RequiredId();
        RuleFor(command => command.SoftwareSystemId).RequiredId();
    }
}

public sealed class RenameResourceCommandValidator : AbstractValidator<RenameResourceCommand>
{
    public RenameResourceCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).QualifiedName();
    }
}

public sealed class ListResourcesQueryValidator : AbstractValidator<ListResourcesQuery>
{
    public ListResourcesQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}
