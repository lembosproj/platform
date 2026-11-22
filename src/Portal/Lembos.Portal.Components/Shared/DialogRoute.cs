namespace Lembos.Portal.Components.Shared;

/// <summary>
/// A dialog that an address can open, and the permission under which the action that opens it is offered.
/// </summary>
/// <remarks>
/// The permission is part of the route, not left to the button, because a dialog key is an address. A pasted
/// <c>?dialog=archive</c> reaches the dialog without passing the <c>PermissionView</c> that hid the button. Without
/// the permission here, it would open a form whose only outcome is a refusal: a screen that lies (ADR017). The
/// permission is required, so a route cannot be declared without saying who it is for. It is the same constant that
/// the button's gate names, which is the one the command declares.
/// </remarks>
public sealed record DialogRoute(string Permission, Func<Task> Open);
