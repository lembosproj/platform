using System.Security.Claims;
using System.Text.Json;
using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// Who each schema is served to: the platform's own machines the internal one, everybody else the public one (ADR006).
/// </summary>
/// <remarks>
/// The policies alone. Which listener each schema answers on is told by the port a connection arrived on, which only a
/// real listener has — the integration suite's <c>InternalListenerTests</c> covers that half.
/// </remarks>
[TestClass]
public class InternalListenerTests
{
    private static readonly Guid Person = Guid.CreateVersion7();

    private static async Task<bool> ServedAsync(string policy, ClaimsPrincipal caller)
    {
        var services = new ServiceCollection().AddLogging().AddInternalListenerPolicies().BuildServiceProvider();
        var authorization = services.GetRequiredService<IAuthorizationService>();

        return (await authorization.AuthorizeAsync(caller, policy)).Succeeded;
    }

    private static ClaimsPrincipal Token(Guid subject, Guid? actor = null)
    {
        List<Claim> claims = [new("sub", subject.ToString())];

        if (actor is { } acting)
            claims.Add(new Claim(LembosClaims.Actor, JsonSerializer.Serialize(new { sub = acting.ToString() })));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Bearer"));
    }

    // Why: a machine key that leaks is worth nothing from where only the published origins reach only if its token is
    // refused there. Served on the public schema, it would run every public write the machine's role holds — from
    // anywhere the ingress answers.
    [TestMethod]
    [DynamicData(nameof(Machines))]
    public async Task AMachinesToken_IsServedTheInternalSchema_AndNotThePublicOne(string clientId)
    {
        var machine = Token(BuiltInServiceAccounts.ForClient(clientId)!.Id);

        Assert.IsTrue(await ServedAsync(InternalListener.InternalCallers, machine));
        Assert.IsFalse(await ServedAsync(InternalListener.PublicCallers, machine));
    }

    public static IEnumerable<object[]> Machines =>
        BuiltInServiceAccounts.All.Where(account => !account.RequiresDelegation).Select(account => new object[] { account.ClientId });

    // Why: the internal schema runs what only the platform may — a run's lifecycle, a credential issued for a check. A
    // person's token there would meet those operations behind nothing but a permission check, and one mistaken grant.
    [TestMethod]
    public async Task APersonsToken_IsServedThePublicSchema_AndNotTheInternalOne()
    {
        var person = Token(Person);

        Assert.IsTrue(await ServedAsync(InternalListener.PublicCallers, person));
        Assert.IsFalse(await ServedAsync(InternalListener.InternalCallers, person));
    }

    // Why: the Agent Runner acts only for a person, and the token it is exchanged for names that person. Taken for a
    // machine, an agent would be refused everything its person may do, and offered what only the platform may.
    [TestMethod]
    public async Task TheAgentRunnerActingForAPerson_IsServedWhereThePersonIs()
    {
        var delegated = Token(Person, actor: BuiltInServiceAccounts.AgentRunner.Id);

        Assert.IsTrue(await ServedAsync(InternalListener.PublicCallers, delegated));
        Assert.IsFalse(await ServedAsync(InternalListener.InternalCallers, delegated));
    }

    [TestMethod]
    public async Task NobodyIsServedEitherSchema_WithoutAToken()
    {
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());

        Assert.IsFalse(await ServedAsync(InternalListener.InternalCallers, anonymous));
        Assert.IsFalse(await ServedAsync(InternalListener.PublicCallers, anonymous));
    }
}
