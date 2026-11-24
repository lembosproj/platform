using Lembos.Components.Icons;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class AuditEventName : ComponentBase
{
    [Parameter, EditorRequired] public string Value { get; set; } = string.Empty;

    /// <summary>
    /// Starts with a glyph for the type of change. This is for a row in a trail, not for a name in a sentence.
    /// </summary>
    [Parameter] public bool Toned { get; set; }

    private static readonly (string Suffix, string Icon, Color Color)[] Tones =
    [
        ("created", LembosIcons.Ui.Add, Color.Success),
        ("registered", LembosIcons.Ui.Add, Color.Success),
        ("invited", LembosIcons.Ui.PersonAdd, Color.Success),
        ("published", LembosIcons.Ui.Check, Color.Success),
        ("restored", LembosIcons.Ui.Restore, Color.Success),
        ("archived", LembosIcons.Ui.Archive, Color.Error),
        ("deleted", LembosIcons.Ui.Delete, Color.Error),
        ("removed", LembosIcons.Ui.Delete, Color.Error),
        ("withdrawn", LembosIcons.Ui.Archive, Color.Error),
        ("deprecated", LembosIcons.Ui.Warning, Color.Warning),
        ("failed", LembosIcons.Ui.Warning, Color.Error),
        ("renamed", LembosIcons.Ui.Rename, Color.Info),
        ("moved", LembosIcons.Ui.Move, Color.Info),
        ("owner-changed", LembosIcons.Ui.ChangeOwner, Color.Secondary)
    ];

    /// <summary>
    /// The glyph and colour for the type of change an event makes, chosen by the verb its name ends with.
    /// </summary>
    public static (string Icon, Color Color) ToneOf(string value)
    {
        foreach (var (suffix, icon, color) in Tones)
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return (icon, color);
        }

        return (LembosIcons.Ui.Edit, Color.Primary);
    }

    private string Humanised => Humanise(Value);

    /// <summary>The event's name as a phrase: "catalog-entity-renamed" becomes "Catalog entity renamed".</summary>
    public static string Humanise(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return value;

        var words = value.Replace('-', ' ').Replace('_', ' ').Trim();

        // Sentence case rather than title case: this is a phrase, and title case would make every row
        // read as a heading. The rest is left alone rather than lowercased, so an identifier that
        // carries an acronym — "api-spec-version-published" — is not flattened on the way through.
        return char.ToUpperInvariant(words[0]) + words[1..];
    }
}
