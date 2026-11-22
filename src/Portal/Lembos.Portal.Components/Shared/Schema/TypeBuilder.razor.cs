using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Schema;

public partial class TypeBuilder : ComponentBase
{
    [Parameter, EditorRequired] public SchemaTypeDraft Type { get; set; } = null!;

    /// <summary>Called when a kind or a value changes, which changes what follows the type.</summary>
    [Parameter] public EventCallback Changed { get; set; }

    /// <summary>The kinds offered, in the words of the level's tool (<see cref="SchemaTypeDraft.KindsFor"/>).</summary>
    [Parameter] public IReadOnlyList<(string Type, string Label)> Kinds { get; set; } = SchemaTypeDraft.KindsFor(null);

    /// <summary>Whether the kind needs any details. A string or a number needs none.</summary>
    private bool HasDetails =>
        Type.Type is SchemaTypeDraft.Tuple or SchemaTypeDraft.OneOf or SchemaTypeDraft.Json
        || Type is { Type: SchemaTypeDraft.List or SchemaTypeDraft.Map, Items: not null };

    /// <summary>The kinds that a tuple's position takes: those that need no further details.</summary>
    private static readonly string[] PositionKinds =
    [
        SchemaTypeDraft.Text, SchemaTypeDraft.Integer, SchemaTypeDraft.Number, SchemaTypeDraft.Boolean, SchemaTypeDraft.Any
    ];

    private Task ValuesChanged(string values)
    {
        Type.Values = values;
        return Changed.InvokeAsync();
    }

    private Task ItemValuesChanged(string values)
    {
        if (Type.Items is { } items)
            items.Values = values;

        return Changed.InvokeAsync();
    }

    private Task BecomePosition(int index, string? kind)
    {
        Type.Positions[index].Become(kind ?? Type.Positions[index].Type);
        return Changed.InvokeAsync();
    }

    private Task AddPosition()
    {
        Type.Positions.Add(new SchemaTypeDraft());
        return Changed.InvokeAsync();
    }

    private Task RemovePosition(int index)
    {
        Type.Positions.RemoveAt(index);
        return Changed.InvokeAsync();
    }

    private Task BecomeItems(string? kind)
    {
        if (Type.Items is { } items)
            items.Become(kind ?? items.Type);

        return Changed.InvokeAsync();
    }
}
