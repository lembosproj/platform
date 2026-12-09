using System.Text.RegularExpressions;
using Lembos.Components.Icons;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Reference;

public partial class ApiReference : LembosPageBase
{
    private const string TypeParam = "type";
    private const string SearchParam = "q";
    private const string TabParam = "tab";
    private const string FieldParam = "field";
    private const string ExampleParam = "example";
    private const string PlaygroundTab = "playground";

    public const string Path = "/reference/api";

    /// <summary>The tabs in the order they render. The first is the one that an address without a tab opens.</summary>
    private static readonly IReadOnlyList<string> Tabs = [StartTab, ReferenceTab, PlaygroundTab];

    private const string StartTab = "start";
    private const string ReferenceTab = "reference";

    /// <summary>The playground, started from a root query field or, given null, from a blank query.</summary>
    public static string PlaygroundHref(string? fieldName) =>
        $"{Path}?{TabParam}={PlaygroundTab}" + (fieldName is null ? "" : $"&{FieldParam}={Uri.EscapeDataString(fieldName)}");

    /// <summary>What the playground holds, kept here because a tab is rebuilt each time it opens.</summary>
    private readonly ApiConsoleState _console = new();

    protected int TabIndex { get; private set; }

    /// <summary>The root query field the playground starts from, or null for a blank query.</summary>
    protected ApiField? TryField { get; private set; }

    /// <summary>The Portal's own query the playground starts from, which comes before a field.</summary>
    protected ApiExample? Example { get; private set; }

    // No kind and no module: the reference is about the platform, beside the modules rather than under one.
    protected override PageDescriptor? Descriptor => null;

    /// <summary>The reference, then the type in view, so the trail says which entry a shared link opened.</summary>
    /// <remarks>
    /// A type is shown under the module the list groups it in, so a shared link says where in the reference it is;
    /// the queries and the mutations belong to no one module.
    /// </remarks>
    protected override IReadOnlyList<BreadcrumbItem>? Trail
    {
        get
        {
            var root = new BreadcrumbItem("Platform API", href: Path, icon: LembosIcons.ApiReference);
            return (TabIndex, Selected) switch
            {
                (0, _) => [root, new BreadcrumbItem("Getting started", href: null, disabled: true)],
                (2, _) => [root, new BreadcrumbItem("Playground", href: null, disabled: true)],
                (_, { Kind: ApiTypeKind.Operations } operations) =>
                    [root, new BreadcrumbItem(TitleOf(operations), href: null, disabled: true)],
                (_, { } type) =>
                [
                    root,
                    new BreadcrumbItem(ApiSchema.ModuleTitle(type.Module), href: null, disabled: true),
                    new BreadcrumbItem(type.Name, href: null, disabled: true)
                ],
                _ => [new BreadcrumbItem("Platform API", href: null, disabled: true, icon: LembosIcons.ApiReference)]
            };
        }
    }

    [Inject] private PlatformApiAddress Address { get; set; } = null!;

    [Inject] private PortalInterop Interop { get; set; } = null!;

    /// <summary>The mutation whose command was copied last, so only its button says so.</summary>
    private string? _copiedCurl;

    /// <summary>A mutation as a command: its sample, with each required input field to fill in, and the person's token.</summary>
    private async Task CopyCurlAsync(ApiField field)
    {
        var sample = ApiSampleQuery.For(field, Schema, mutation: true);
        _copiedCurl = await Interop.CopyTextAsync(ApiCurl.For(Address.GraphQLUrl, sample.Document, sample.Variables))
            ? field.Name
            : null;
    }

    protected ApiSchema Schema { get; } = ApiSchema.Current;

    protected string? Search { get; private set; }

    protected ApiType? Selected { get; private set; }

    protected IReadOnlyList<ApiType> Shown { get; private set; } = [];

    /// <summary>The list down the side: the operations, then each module's types, then the types they share.</summary>
    protected IReadOnlyList<TypeGroup> Groups { get; private set; } = [];

    /// <summary>A group in the list. Open when a search narrows it, or when it holds the type in view.</summary>
    protected sealed record TypeGroup(string Title, IReadOnlyList<ApiType> Types, bool Open);

    protected override void OnQueryParamsChanged(QueryParamState query)
    {
        Search = query.Get(SearchParam);
        // An address that names a type or a search is the reference's, from before it had a tab of its own or from a
        // link into it; anything else without a tab opens where a new reader starts.
        var tab = query.Get(TabParam)
                  ?? (query.Get(TypeParam) is not null || query.Get(SearchParam) is not null ? ReferenceTab : StartTab);
        TabIndex = Math.Max(0, Tabs.ToList().IndexOf(tab));
        var field = query.Get(FieldParam);
        TryField = Schema.Find("Query")?.Fields.FirstOrDefault(candidate => candidate.Name == field);
        Example = ApiExamples.Find(query.Get(ExampleParam));
        // The queries when the address names no type, or one the contract no longer has: where a client starts.
        Selected = Schema.Find(query.Get(TypeParam)) ?? Schema.Find("Query");
        Shown = Schema.Search(Search);
        var searching = !string.IsNullOrWhiteSpace(Search);
        var operations = Shown.Where(type => type.Kind == ApiTypeKind.Operations).ToList();
        var byModule = Shown.Where(type => type.Kind != ApiTypeKind.Operations)
            .ToLookup(type => ApiSchema.ModuleTitle(type.Module));
        Groups = [
            .. operations.Count > 0 ? [new TypeGroup("Operations", operations, Open: true)] : Array.Empty<TypeGroup>(),
            .. ApiSchema.Modules.Select(module => module.Title).Append(ApiSchema.SharedTitle)
                .Where(title => byModule[title].Any())
                .Select(title => new TypeGroup(
                    title,
                    [.. byModule[title].OrderBy(type => type.Name, StringComparer.Ordinal)],
                    Open: searching || byModule[title].Contains(Selected)))];
        RefreshBreadcrumbs();
    }

    private void OnExampleChanged(ApiExample? example) =>
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            [TabParam] = PlaygroundTab,
            [ExampleParam] = example?.Name,
            [FieldParam] = null
        }));

    private void OnTabChanged(int index) => SetQueryParam(TabParam, index < 0 || index >= Tabs.Count ? null : Tabs[index]);

    private void OnSearchChanged(string? text) =>
        SetQueryParam(SearchParam, string.IsNullOrWhiteSpace(text) ? null : text);

    /// <summary>A type's entry, keeping the search, so following a field's type does not lose the list.</summary>
    protected string HrefFor(string typeName) =>
        Navigation.GetUriWithQueryParameter(TypeParam, typeName);

    protected bool IsOpen(ApiType type) => type.Name == Selected?.Name;

    /// <summary>The roots under the names a client knows them by; every other type under its own.</summary>
    protected static string TitleOf(ApiType type) =>
        ApiSchema.RootTitles.TryGetValue(type.Name, out var title) ? title : type.Name;

    protected static string FieldsTitle(ApiType type) =>
        type.Kind == ApiTypeKind.Input ? "Input fields" : "Fields";

    /// <summary>
    /// A description as plain text. Descriptions may use Markdown, and the ones Hot Chocolate writes for a list's
    /// arguments do ("the first _n_ elements"); a mark shown as itself reads as a typo.
    /// </summary>
    protected static string Plain(string? text) =>
        text is null ? string.Empty : Emphasis().Replace(text, "$1");

    [GeneratedRegex(@"(?<!\w)[_*](\w+)[_*](?!\w)")]
    private static partial Regex Emphasis();

    protected static string KindLabel(ApiTypeKind kind) => kind switch
    {
        ApiTypeKind.Operations => "Operations",
        ApiTypeKind.Object => "Object",
        ApiTypeKind.Interface => "Interface",
        ApiTypeKind.Union => "Union",
        ApiTypeKind.Input => "Input",
        ApiTypeKind.Enum => "Enum",
        ApiTypeKind.Scalar => "Scalar",
        _ => kind.ToString()
    };

    /// <summary>What sets a type apart in the list, beside its name. An object is most of them, so it says nothing.</summary>
    protected static string? KindMark(ApiTypeKind kind) => kind switch
    {
        ApiTypeKind.Interface => "interface",
        ApiTypeKind.Union => "union",
        ApiTypeKind.Input => "input",
        ApiTypeKind.Enum => "enum",
        ApiTypeKind.Scalar => "scalar",
        _ => null
    };

    /// <summary>A root type's fields by the module each is tagged with, in the modules' order, untagged ones last.</summary>
    protected static IReadOnlyList<(string Title, string Anchor, IReadOnlyList<ApiField> Fields)> ByModule(ApiType root)
    {
        var tagged = root.Fields.ToLookup(field => ApiSchema.ModuleTitle(field.Module));
        return [.. ApiSchema.Modules.Select(module => module.Title).Append(ApiSchema.SharedTitle)
            .Where(title => tagged[title].Any())
            .Select(title => (title, $"module-{title.ToLowerInvariant()}", (IReadOnlyList<ApiField>)[.. tagged[title]]))];
    }
}
