using FluentValidation;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

namespace Lembos.Orchestrator.Application.Validation;

public sealed class InviteUserCommandValidator : AbstractValidator<InviteUserCommand>
{
    public InviteUserCommandValidator()
    {
        RuleFor(command => command.Name).PlainName();
        RuleFor(command => command.Email).NotEmpty().EmailAddress().MaximumLength(320);
    }
}

public sealed class ChangeUserEmailCommandValidator : AbstractValidator<ChangeUserEmailCommand>
{
    public ChangeUserEmailCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Email).NotEmpty().EmailAddress().MaximumLength(320);
    }
}

public sealed class UpdateUserNameCommandValidator : AbstractValidator<UpdateUserNameCommand>
{
    public UpdateUserNameCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).PlainName();
    }
}

public sealed class AssignRoleToUserCommandValidator : AbstractValidator<AssignRoleToUserCommand>
{
    public AssignRoleToUserCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.RoleId).RequiredId();
    }
}

public sealed class ListUsersQueryValidator : AbstractValidator<ListUsersQuery>
{
    public ListUsersQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class CreateGroupCommandValidator : AbstractValidator<CreateGroupCommand>
{
    public CreateGroupCommandValidator() => RuleFor(command => command.Name).PlainName();
}

public sealed class UpdateGroupNameCommandValidator : AbstractValidator<UpdateGroupNameCommand>
{
    public UpdateGroupNameCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).PlainName();
    }
}

public sealed class AddGroupMemberCommandValidator : AbstractValidator<AddGroupMemberCommand>
{
    public AddGroupMemberCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.UserId).RequiredId();
    }
}

public sealed class ChangeGroupParentCommandValidator : AbstractValidator<ChangeGroupParentCommand>
{
    public ChangeGroupParentCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        // Self-parenting is caught by the aggregate's cycle check too, but rejecting it here means the
        // ancestor walk is never issued for a request that cannot succeed.
        RuleFor(command => command.ParentGroupId)
            .Must((command, parentId) => parentId != command.Id)
            .WithMessage("A group cannot be its own parent.");
    }
}

public sealed class ListGroupsQueryValidator : AbstractValidator<ListGroupsQuery>
{
    public ListGroupsQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class CreateRoleCommandValidator : AbstractValidator<CreateRoleCommand>
{
    public CreateRoleCommandValidator() => RuleFor(command => command.Name).PlainName();
}

public sealed class UpdateRoleNameCommandValidator : AbstractValidator<UpdateRoleNameCommand>
{
    public UpdateRoleNameCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Name).PlainName();
    }
}

public sealed class AddRolePermissionCommandValidator : AbstractValidator<AddRolePermissionCommand>
{
    public AddRolePermissionCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Permission).NotEmpty();
    }
}

public sealed class ListRolesQueryValidator : AbstractValidator<ListRolesQuery>
{
    public ListRolesQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

// ── Service accounts ──

public sealed class CreateServiceAccountCommandValidator : AbstractValidator<CreateServiceAccountCommand>
{
    public CreateServiceAccountCommandValidator()
    {
        RuleFor(command => command.Name).PlainName();
        RuleFor(command => command.OwnerGroupId).RequiredId();
    }
}

public sealed class AddServiceAccountKeyCommandValidator : AbstractValidator<AddServiceAccountKeyCommand>
{
    public AddServiceAccountKeyCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.PublicKey).NotEmpty();
    }
}

public sealed class RemoveServiceAccountKeyCommandValidator : AbstractValidator<RemoveServiceAccountKeyCommand>
{
    public RemoveServiceAccountKeyCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.KeyId).NotEmpty();
    }
}

public sealed class GrantServiceAccountReachCommandValidator : AbstractValidator<GrantServiceAccountReachCommand>
{
    public GrantServiceAccountReachCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.GroupId).RequiredId();
    }
}

public sealed class RevokeServiceAccountReachCommandValidator : AbstractValidator<RevokeServiceAccountReachCommand>
{
    public RevokeServiceAccountReachCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.GroupId).RequiredId();
    }
}

public sealed class GrantServiceAccountOrganizationReachCommandValidator
    : AbstractValidator<GrantServiceAccountOrganizationReachCommand>
{
    public GrantServiceAccountOrganizationReachCommandValidator() =>
        RuleFor(command => command.Id).RequiredId();
}

public sealed class RevokeServiceAccountOrganizationReachCommandValidator
    : AbstractValidator<RevokeServiceAccountOrganizationReachCommand>
{
    public RevokeServiceAccountOrganizationReachCommandValidator() =>
        RuleFor(command => command.Id).RequiredId();
}

public sealed class ListNotificationsQueryValidator : AbstractValidator<ListNotificationsQuery>
{
    public ListNotificationsQueryValidator() => this.PagingRules(query => query.Page, query => query.PageSize);
}

public sealed class MarkNotificationsReadCommandValidator : AbstractValidator<MarkNotificationsReadCommand>
{
    public MarkNotificationsReadCommandValidator()
    {
        RuleFor(command => command.Ids).NotEmpty().Must(ids => ids.Count <= 100).WithMessage("Mark at most 100 at a time.");
        RuleForEach(command => command.Ids).RequiredId();
    }
}

public sealed class MarkNotificationUnreadCommandValidator : AbstractValidator<MarkNotificationUnreadCommand>
{
    public MarkNotificationUnreadCommandValidator() => RuleFor(command => command.Id).RequiredId();
}

internal sealed class DeliverNotificationsCommandValidator : AbstractValidator<DeliverNotificationsCommand>
{
    public DeliverNotificationsCommandValidator()
    {
        RuleFor(command => command.AuditEntryIds).NotEmpty();
        RuleForEach(command => command.AuditEntryIds).RequiredId();
    }
}

public sealed class SetMyNotificationTopicsCommandValidator : AbstractValidator<SetMyNotificationTopicsCommand>
{
    public SetMyNotificationTopicsCommandValidator()
    {
        RuleFor(command => command.Channel).NotEmpty();
        RuleFor(command => command.Topics).NotNull();
    }
}

public sealed class AddGroupNotificationDestinationCommandValidator : AbstractValidator<AddGroupNotificationDestinationCommand>
{
    public AddGroupNotificationDestinationCommandValidator()
    {
        RuleFor(command => command.GroupId).RequiredId();
        RuleFor(command => command.Address).NotNull().SetValidator(new GroupDestinationAddressInputValidator());
        RuleFor(command => command.Topics).NotEmpty().WithMessage("Choose at least one topic to send there.");
    }
}

public sealed class UpdateGroupNotificationDestinationCommandValidator : AbstractValidator<UpdateGroupNotificationDestinationCommand>
{
    public UpdateGroupNotificationDestinationCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Topics).NotNull();
    }
}

public sealed class ConnectNotificationDestinationCommandValidator : AbstractValidator<ConnectNotificationDestinationCommand>
{
    public ConnectNotificationDestinationCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Code).NotEmpty().MaximumLength(32);
    }
}

public sealed class SetMyNotificationAddressCommandValidator : AbstractValidator<SetMyNotificationAddressCommand>
{
    public SetMyNotificationAddressCommandValidator() =>
        RuleFor(command => command.Address).NotNull().SetValidator(new PersonalDestinationAddressInputValidator());
}

/// <summary>Checks each member's field by its length. The mapping checks which member is set.</summary>
public sealed class GroupDestinationAddressInputValidator : AbstractValidator<GroupDestinationAddressInput>
{
    public GroupDestinationAddressInputValidator()
    {
        RuleFor(input => input.Email!.Email).NotEmpty().MaximumLength(DestinationAddress.MaxLength)
            .When(input => input.Email is not null);
        RuleFor(input => input.SlackChannel!.ChannelId).NotEmpty().MaximumLength(DestinationAddress.MaxLength)
            .When(input => input.SlackChannel is not null);

        // A Teams channel is given by its link, which names the channel too and so runs longer than any address kept.
        RuleFor(input => input.TeamsChannel!.Link).NotEmpty().MaximumLength(TeamsChannelLink.MaxLength)
            .When(input => input.TeamsChannel is not null);
    }
}

/// <inheritdoc cref="GroupDestinationAddressInputValidator"/>
public sealed class PersonalDestinationAddressInputValidator : AbstractValidator<PersonalDestinationAddressInput>
{
    public PersonalDestinationAddressInputValidator()
    {
        RuleFor(input => input.SlackMember!.MemberId).NotEmpty().MaximumLength(DestinationAddress.MaxLength)
            .When(input => input.SlackMember is not null);
        RuleFor(input => input.TeamsUser!.Email).NotEmpty().MaximumLength(DestinationAddress.MaxLength)
            .When(input => input.TeamsUser is not null);
    }
}

public sealed class ConnectMyNotificationChannelCommandValidator : AbstractValidator<ConnectMyNotificationChannelCommand>
{
    public ConnectMyNotificationChannelCommandValidator()
    {
        RuleFor(command => command.Channel).NotEmpty();
        RuleFor(command => command.Code).NotEmpty().MaximumLength(32);
    }
}

public sealed class RequestMyNotificationCodeCommandValidator : AbstractValidator<RequestMyNotificationCodeCommand>
{
    public RequestMyNotificationCodeCommandValidator() => RuleFor(command => command.Channel).NotEmpty();
}

public sealed class RemoveMyNotificationChannelCommandValidator : AbstractValidator<RemoveMyNotificationChannelCommand>
{
    public RemoveMyNotificationChannelCommandValidator() => RuleFor(command => command.Channel).NotEmpty();
}

public sealed class RecordNotificationDeliveryCommandValidator : AbstractValidator<RecordNotificationDeliveryCommand>
{
    public RecordNotificationDeliveryCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.Outcome).NotEmpty();
        RuleFor(command => command.PostedIn).MaximumLength(NotificationDelivery.PostedMaxLength);
        RuleFor(command => command.PostedAs).MaximumLength(NotificationDelivery.PostedMaxLength);
    }
}

public sealed class RecordNotificationDestinationCodePostCommandValidator
    : AbstractValidator<RecordNotificationDestinationCodePostCommand>
{
    public RecordNotificationDestinationCodePostCommandValidator()
    {
        RuleFor(command => command.Id).RequiredId();
        RuleFor(command => command.PostedIn).NotEmpty().MaximumLength(NotificationDelivery.PostedMaxLength);
        RuleFor(command => command.PostedAs).NotEmpty().MaximumLength(NotificationDelivery.PostedMaxLength);
    }
}

