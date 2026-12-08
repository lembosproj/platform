using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

/// <remarks>
/// In code-behind, not in the component's <c>@code</c>, because plain C# renders it (the tests' probe list page), and
/// the formatter compiles without the Razor generator.
/// </remarks>
public partial class CursorPager
{
    [Parameter, EditorRequired] public PageLinks Links { get; set; } = PageLinks.None;

    /// <summary>Opens a page. The list writes it to the address, and the navigation that follows reads it.</summary>
    [Parameter] public EventCallback<PageLink> LinkClicked { get; set; }

    private PageLink? Previous => Links.Current > 1 ? Links.To(Links.Current - 1) : null;

    private PageLink? Next => Links.Current < Links.Count ? Links.To(Links.Current + 1) : null;

    /// <summary>The numbers to show in order, with null where pages are left out.</summary>
    private IReadOnlyList<int?> Numbers
    {
        get
        {
            var shown = Links.Nearby.Select(link => link.Number)
                .Append(1)
                .Append(Links.Current)
                .Distinct()
                .Order()
                .ToList();

            List<int?> numbers = [];

            foreach (var number in shown)
            {
                if (numbers.Count > 0 && numbers[^1] is { } before && number > before + 1)
                    numbers.Add(null);
                numbers.Add(number);
            }

            if (shown[^1] < Links.Count)
                numbers.Add(null);

            return numbers;
        }
    }

    private Task Open(PageLink? link) => link is null ? Task.CompletedTask : LinkClicked.InvokeAsync(link);
}
