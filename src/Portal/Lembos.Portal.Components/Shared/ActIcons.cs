using Lembos.Components.Icons;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The icon a dialog's button shows, chosen by the action its label names. This makes the foot of every sheet look the
/// same: a check to save or confirm, a bin to remove, a cross to cancel.
/// </summary>
/// <remarks>
/// The icon is chosen by the label's first word, not at each call site. A dialog shared by many actions
/// (<c>ConfirmDialog</c>, <c>EntityFormDialog</c>) gets its label from the caller. An icon chosen by each caller goes
/// wrong as soon as one caller forgets it.
/// </remarks>
public static class ActIcons
{
    public static string For(string label) =>
        (label.Split(' ', 2)[0].ToLowerInvariant()) switch
        {
            "remove" or "delete" or "discard" or "clear" or "withdraw" or "drop" or "tear" => LembosIcons.Ui.Delete,
            "cancel" or "close" => LembosIcons.Ui.Close,
            "archive" => LembosIcons.Ui.Archive,
            "restore" or "undo" => LembosIcons.Ui.Restore,
            "run" or "rerun" or "retry" or "start" or "trigger" => LembosIcons.Ui.Run,
            "rename" => LembosIcons.Ui.Rename,
            "edit" => LembosIcons.Ui.Edit,
            "add" or "new" or "create" or "declare" => LembosIcons.Ui.Add,
            "deprecate" or "cordon" or "drain" or "freeze" => LembosIcons.Ui.Warning,
            _ => LembosIcons.Ui.Check
        };
}
