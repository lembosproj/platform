using Bunit;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Lembos.Portal.Components.Tests.Rendering;

[TestClass]
public class LembosPageBaseTests : PortalTestContext
{
    // Why: the async query hook runs after the first render, and what it resolves — a filter's name from the id in
    // a pasted link — was left unrendered until some unrelated render came along, so the filter showed as unset
    // above a list it was narrowing.
    [TestMethod]
    public void WhatTheQueryHookResolves_IsRenderedWithoutWaitingForAnotherRender()
    {
        var lookup = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Navigation.NavigateTo("workspace/resources?system=1");

        var cut = Render<ProbeResolvingPage>(parameters => parameters.Add(page => page.Lookup, lookup));
        Assert.Contains("unresolved", cut.Markup);

        lookup.SetResult("checkout/payments");

        cut.WaitForAssertion(() => Assert.Contains("checkout/payments", cut.Markup));
    }

    // Why: a dialog opened from the URL can start work — a source check's polling — that asks for the token after the
    // reader has navigated away; read from a disposed source it threw, and the circuit went down with it.
    [TestMethod]
    public void ADisposedPage_HandsOutACancelledToken_RatherThanThrowing()
    {
        var cut = Render<ProbeTokenPage>();

        cut.Instance.Dispose();

        Assert.IsTrue(cut.Instance.Token.IsCancellationRequested);
    }
}

/// <summary>A page that shows nothing and lends out its cancellation token.</summary>
public sealed class ProbeTokenPage : LembosPageBase
{
    public CancellationToken Token => ComponentCancellationToken;

    protected override PageDescriptor? Descriptor => null;
}

/// <summary>A page whose query hook resolves a name asynchronously, and shows it.</summary>
public sealed class ProbeResolvingPage : LembosPageBase
{
    [Parameter, EditorRequired] public TaskCompletionSource<string> Lookup { get; set; } = null!;

    private string? _resolved;

    protected override PageDescriptor? Descriptor => null;

    protected override async Task OnQueryParamsChangedAsync(QueryParamState query) => _resolved = await Lookup.Task;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "p");
        builder.AddContent(1, _resolved ?? "unresolved");
        builder.CloseElement();
    }
}
