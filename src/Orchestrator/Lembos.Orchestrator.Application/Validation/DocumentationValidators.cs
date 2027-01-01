using FluentValidation;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

namespace Lembos.Orchestrator.Application.Validation;

// Shape only: whether a repository's address is one Git clones, and whether a folder stays inside it, are the
// source's own rules, which name what was expected.

/// <summary>The one set of rules every entity's documentation source is held to.</summary>
public abstract class DocumentationSourceValidator<TCommand> : AbstractValidator<TCommand>
    where TCommand : ISetDocumentationSource
{
    protected DocumentationSourceValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Repository).MaximumLength(DocumentationSource.MaxRepositoryLength);
        RuleFor(command => command.Ref).MaximumLength(DocumentationSource.MaxRefLength);
        RuleFor(command => command.Folder).MaximumLength(DocumentationSource.MaxFolderLength);

        RuleFor(command => command.Ref)
            .NotEmpty()
            .When(command => !string.IsNullOrWhiteSpace(command.Repository))
            .WithMessage("Name the branch or tag the documentation is read at.");
    }
}

public sealed class SetBusinessDomainDocumentationSourceCommandValidator
    : DocumentationSourceValidator<SetBusinessDomainDocumentationSourceCommand>;

public sealed class SetSoftwareSystemDocumentationSourceCommandValidator
    : DocumentationSourceValidator<SetSoftwareSystemDocumentationSourceCommand>;

public sealed class SetComponentDocumentationSourceCommandValidator
    : DocumentationSourceValidator<SetComponentDocumentationSourceCommand>;

public sealed class SetApiDocumentationSourceCommandValidator
    : DocumentationSourceValidator<SetApiDocumentationSourceCommand>;

public sealed class SetResourceDocumentationSourceCommandValidator
    : DocumentationSourceValidator<SetResourceDocumentationSourceCommand>;

public sealed class SetBlueprintDocumentationSourceCommandValidator
    : DocumentationSourceValidator<SetBlueprintDocumentationSourceCommand>;

public sealed class RefreshDocumentationOnPushCommandValidator : AbstractValidator<RefreshDocumentationOnPushCommand>
{
    public RefreshDocumentationOnPushCommandValidator()
    {
        RuleFor(command => command.Repository).NotEmpty().MaximumLength(DocumentationSource.MaxRepositoryLength);
        RuleFor(command => command.Ref).NotEmpty().MaximumLength(DocumentationPush.MaxRefLength);
    }
}

public sealed class StageDocumentationFilesCommandValidator : AbstractValidator<StageDocumentationFilesCommand>
{
    public StageDocumentationFilesCommandValidator()
    {
        RuleFor(command => command.DocumentationId).RequiredId();
        RuleFor(command => command.ReadId).RequiredId();
        RuleFor(command => command.Files).NotEmpty();
    }
}

public sealed class RecordDocumentationReadCommandValidator : AbstractValidator<RecordDocumentationReadCommand>
{
    public RecordDocumentationReadCommandValidator()
    {
        RuleFor(command => command.DocumentationId).RequiredId();
        RuleFor(command => command.ReadId).RequiredId();
        RuleFor(command => command.Files)
            .NotEmpty()
            .When(command => command.Failure is null)
            .WithMessage("A read that succeeded lists the files it found.");
    }
}

public sealed class SearchDocumentationQueryValidator : AbstractValidator<SearchDocumentationQuery>
{
    public const int MaxTextLength = 200;

    public SearchDocumentationQueryValidator()
    {
        RuleFor(query => query.Text)
            .NotEmpty()
            .MaximumLength(MaxTextLength)
            .Must(text => text is null || text.Trim().Length >= 2)
            .WithMessage("Search for at least two letters.");
    }
}
