using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A menu found as a reader meets it: by the name MenuTrigger gives MudMenu's own element, which is the menu's one
/// control, rather than by a button drawn inside it.
/// </summary>
internal static class MenuTriggers
{
    /// <summary>The names of the menus rendered, as a screen reader announces them.</summary>
    public static List<string> MenuNames<TComponent>(this IRenderedComponent<TComponent> cut) where TComponent : IComponent =>
        [.. cut.FindAll(".menu-trigger + .visually-hidden").Select(name => name.TextContent)];

    /// <summary>What takes the click of the menu named <paramref name="name"/>: its drawn control, or MenuTrigger itself.</summary>
    public static IElement MenuNamed<TComponent>(this IRenderedComponent<TComponent> cut, string name) where TComponent : IComponent
    {
        var trigger = cut.FindAll(".menu-trigger").Single(trigger => trigger.NextElementSibling?.TextContent == name);
        var drawn = trigger.FirstElementChild;
        return drawn is not null && drawn.HasAttribute("blazor:onclick") ? drawn : trigger;
    }
}
