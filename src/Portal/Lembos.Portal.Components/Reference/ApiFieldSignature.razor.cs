using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Lembos.Portal.Components.Reference;

public partial class ApiFieldSignature : ComponentBase
{
    [Parameter, EditorRequired] public ApiField Field { get; set; } = null!;

    [Parameter, EditorRequired] public ApiSchema Schema { get; set; } = null!;

    /// <summary>The address of a type's entry in the reference.</summary>
    [Parameter, EditorRequired] public Func<string, string> Href { get; set; } = null!;

    // Built in code, because in markup every line break between the parts would print as a space inside the code.
    private RenderFragment Signature => builder =>
    {
        var sequence = 0;
        builder.OpenElement(sequence++, "span");
        builder.AddAttribute(sequence++, "class", "api-name");
        builder.AddContent(sequence++, Field.Name);
        builder.CloseElement();

        if (Field.Arguments.Count > 0)
        {
            builder.AddContent(sequence++, "(");
            for (var index = 0; index < Field.Arguments.Count; index++)
            {
                var argument = Field.Arguments[index];
                builder.AddContent(sequence++, index == 0 ? $"{argument.Name}: " : $", {argument.Name}: ");
                TypeOf(builder, ref sequence, argument);
            }

            builder.AddContent(sequence++, ")");
        }

        builder.AddContent(sequence++, ": ");
        TypeOf(builder, ref sequence, Field);
    };

    private void TypeOf(RenderTreeBuilder builder, ref int sequence, ApiField field)
    {
        if (Schema.Find(field.TypeName) is null)
        {
            builder.AddContent(sequence++, field.Type);
            return;
        }

        builder.OpenElement(sequence++, "a");
        builder.AddAttribute(sequence++, "href", Href(field.TypeName));
        builder.AddContent(sequence++, field.Type);
        builder.CloseElement();
    }
}
