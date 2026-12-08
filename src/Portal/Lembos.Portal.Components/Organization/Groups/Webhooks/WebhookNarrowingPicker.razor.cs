using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks;

public partial class WebhookNarrowingPicker : ComponentBase, IDisposable
{
    // The commands' own property names, which is how the server keys a refusal to the field that caused it.
    private const string EnvironmentIdsField = "EnvironmentIds";
    private const string SubjectIdsField = "SubjectIds";

    /// <summary>As many environments as the API answers in one page — more than a group owns.</summary>
    private const int EnvironmentLimit = 50;

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid GroupId { get; set; }

    [Parameter, EditorRequired] public string GroupName { get; set; } = string.Empty;

    /// <summary>
    /// Whether the webhook covers subgroups. This decides whose environments and catalogue are offered.
    /// </summary>
    [Parameter] public bool IncludeSubgroups { get; set; }

    [Parameter] public IReadOnlyList<WebhookPick> Environments { get; set; } = [];

    [Parameter] public EventCallback<IReadOnlyList<WebhookPick>> EnvironmentsChanged { get; set; }

    [Parameter] public IReadOnlyList<WebhookPick> Subjects { get; set; } = [];

    [Parameter] public EventCallback<IReadOnlyList<WebhookPick>> SubjectsChanged { get; set; }

    /// <summary>What the server refused in the sheet's last attempt, by field.</summary>
    [Parameter] public IReadOnlyDictionary<string, string[]>? Errors { get; set; }

    private readonly CancellationTokenSource _cancellation = new();

    /// <summary>The groups whose environments and catalogue are offered. Null until the server has answered.</summary>
    private IReadOnlyList<Guid>? _owners;

    private IReadOnlyList<WebhookPick> _offered = [];
    private string? _error;
    private (Guid GroupId, bool IncludeSubgroups)? _loadedFor;
    private string _subjectType = WebhookPick.Component;

    /// <summary>Bumped after each pick, so the search field starts empty for the next one.</summary>
    private int _pickerKey;

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedFor != (GroupId, IncludeSubgroups))
            await LoadAsync();
    }

    /// <summary>
    /// Loads the groups the webhook covers, as the server answers them, and then their environments. It asks again
    /// when the sheet's subgroups switch changes, so what is offered is what the command will accept.
    /// </summary>
    private async Task LoadAsync()
    {
        _loadedFor = (GroupId, IncludeSubgroups);
        _error = null;
        _owners = null;

        try
        {
            var covered = await Orchestrator.GetWebhookCoveredGroups.ExecuteAsync(GroupId, IncludeSubgroups, _cancellation.Token);

            if (covered.IsErrorResult())
            {
                _error = covered.Errors[0].Message;
                return;
            }

            var owners = covered.Data?.WebhookCoveredGroupIds ?? [];
            var environments = await Orchestrator.ListEnvironments.ExecuteAsync(
                search: null, status: "Active", type: null, stage: null,
                first: EnvironmentLimit, after: null, last: null, before: null, ownerIds: owners,
                cancellationToken: _cancellation.Token);

            if (environments.IsErrorResult())
            {
                _error = environments.Errors[0].Message;
                return;
            }

            _offered =
            [
                .. (environments.Data?.EnvironmentsConnection?.Nodes ?? [])
                    .Select(environment => new WebhookPick(WebhookPick.Environment, environment.Id, environment.QualifiedName))
            ];
            _owners = owners;
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }

    /// <summary>
    /// The group's environments, and any picked environment that is no longer one of them, for example after the
    /// subgroups switch was turned off. Such a pick stays on screen so that the user can take it off. The server's
    /// refusal then names it, rather than the pick disappearing without notice.
    /// </summary>
    private IReadOnlyList<WebhookPick> EnvironmentOptions => [.. _offered.UnionBy(Environments, pick => pick.Id)];

    private IReadOnlyCollection<Guid> EnvironmentIds => [.. Environments.Select(environment => environment.Id)];

    private string EnvironmentName(Guid id) => EnvironmentOptions.FirstOrDefault(option => option.Id == id)?.Name ?? string.Empty;

    private Task EnvironmentsPicked(IReadOnlyCollection<Guid>? ids)
    {
        var picked = ids?.ToHashSet() ?? [];

        return EnvironmentsChanged.InvokeAsync([.. EnvironmentOptions.Where(option => picked.Contains(option.Id))]);
    }

    private EntityType SubjectEntityType => _subjectType == WebhookPick.Resource ? EntityTypes.Resources : EntityTypes.Components;

    private IReadOnlyCollection<Guid> PickedSubjectIds => [.. Subjects.Select(subject => subject.Id)];

    private void SubjectTypeChanged(string? type)
    {
        _subjectType = type ?? WebhookPick.Component;
        _pickerKey++;
    }

    private EventCallback<CatalogTargetOption?> SubjectPicked =>
        EventCallback.Factory.Create<CatalogTargetOption?>(this, option =>
        {
            if (option is null)
                return Task.CompletedTask;

            _pickerKey++;
            return SubjectsChanged.InvokeAsync([.. Subjects, new WebhookPick(option.TargetType, option.Id, option.QualifiedName)]);
        });

    private Task UnpickAsync(WebhookPick subject) => SubjectsChanged.InvokeAsync([.. Subjects.Where(picked => picked != subject)]);

    private static string SubjectLabel(WebhookPick subject) =>
        subject.Type == WebhookPick.Resource ? $"Resource {subject.Name}" : $"Component {subject.Name}";

    public void Dispose()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
    }
}
