using System.Text.Json;
using Lembos.Identity.Client;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// That a person who belongs to a group can write something that group owns.
/// </summary>
/// <remarks>
/// <b>This test is the release gate for ownership reach, and its absence was the finding.</b> Ownership reach
/// was read from a token claim that nothing ever wrote, so every ownership-scoped command in the platform was
/// refused for every person — and nothing caught it, because the handler tests supply the group ids themselves
/// and the only end-to-end flow that existed touched <c>User</c>, one of the few unowned aggregates.
/// <para>
/// So this runs the whole chain against the deployed pair: sign in as a person, put them in a group, and have
/// them create something that group owns. The permission layer is satisfied throughout — the administrator
/// holds every permission — which is what makes a refusal here evidence about reach and nothing else.
/// </para>
/// </remarks>
[TestClass]
public class OwnershipReachTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string CreateGroup = """
        mutation CreateGroup($input: CreateGroupInput!) {
          createGroup(input: $input) { group { id name } errors { __typename ... on Error { message } } }
        }
        """;

    private const string AddMember = """
        mutation AddGroupMember($input: AddGroupMemberInput!) {
          addGroupMember(input: $input) { group { id } errors { __typename ... on Error { message } } }
        }
        """;

    private const string CreateBusinessDomain = """
        mutation CreateBusinessDomain($input: CreateBusinessDomainInput!) {
          createBusinessDomain(input: $input) { businessDomain { id qualifiedName } errors { __typename ... on Error { message } } }
        }
        """;

    private const string ServiceAccountReach = """
        mutation Reach(
          $organization: GrantServiceAccountOrganizationReachInput!,
          $group: GrantServiceAccountReachInput!,
          $grantOrganization: Boolean!,
          $grantGroup: Boolean!
        ) {
          grantOrganization: grantServiceAccountOrganizationReach(input: $organization) @include(if: $grantOrganization) {
            serviceAccount { id } errors { __typename ... on Error { message } }
          }
          grantGroup: grantServiceAccountReach(input: $group) @include(if: $grantGroup) {
            serviceAccount { id } errors { __typename ... on Error { message } }
          }
        }
        """;

    /// <summary>A name nothing else in the shared database can collide with.</summary>
    private static string Unique(string prefix) => $"{prefix}-{Guid.CreateVersion7():N}"[..24];

    private async Task<Guid> CreateGroupAsync(string token)
    {
        var response = await PlatformCalls.GraphQlAsync(
            token, CreateGroup, new { input = new { name = Unique("reach") } }, TestContext.CancellationToken);

        PlatformCalls.AssertMade(response);

        return response.GetProperty("data").GetProperty("createGroup").GetProperty("group").GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> CreateDomainOwnedByAsync(string token, Guid ownerId) =>
        await PlatformCalls.GraphQlAsync(
            token,
            CreateBusinessDomain,
            new { input = new { name = Unique("dom"), ownerId, type = "BusinessArea" } },
            TestContext.CancellationToken);

    // Why: the ordinary authorized write, which did not work at all. If reach is resolved from the
    // Orchestrator's own tables this passes; if it is read from a claim, it is refused with "Not permitted."
    [TestMethod]
    public async Task AGroupMemberCanCreateSomethingTheirGroupOwns()
    {
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);
        var groupId = await CreateGroupAsync(token);

        var joined = await PlatformCalls.GraphQlAsync(
            token,
            AddMember,
            new { input = new { id = groupId, userId = Core.Authorization.GlobalAdminUser.Id } },
            TestContext.CancellationToken);

        PlatformCalls.AssertMade(joined);

        var created = await CreateDomainOwnedByAsync(token, groupId);

        PlatformCalls.AssertMade(created, "A member of the owning group was refused");

        Assert.AreNotEqual(
            Guid.Empty,
            created.GetProperty("data").GetProperty("createBusinessDomain").GetProperty("businessDomain").GetProperty("id").GetGuid());
    }

    // Why: the other half, and the reason the fix cannot simply be "let everyone through". Reach that admits a
    // non-member is not reach at all, and this is the assertion that would catch a guard quietly disabled.
    [TestMethod]
    public async Task ANonMemberCannotCreateSomethingThatGroupOwns()
    {
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);

        // Created and left alone: nobody is added to it, so the administrator reaches it through no group.
        var groupId = await CreateGroupAsync(token);

        var refused = await CreateDomainOwnedByAsync(token, groupId);

        CollectionAssert.Contains(
            PlatformCalls.ErrorCodesOf(refused).ToList(),
            "FORBIDDEN",
            "Creating an entity owned by a group the principal does not belong to should be refused: "
            + refused);

        Assert.Contains("does not own", PlatformCalls.ErrorMessagesOf(refused));
    }

    // Why: delegation narrows reach as well as permissions (ADR006), and the reach half is answered here, from the
    // account the delegated token names as acting. Identity wrote that under a name the Orchestrator never read, so
    // every delegated call found nobody acting and reached everything the person did — an integration acting for an
    // administrator reached the whole organisation. Only a real exchange, introspected, shows which name arrives.
    //
    // The agent runner normally reaches the whole organisation, which would hide the intersection; it is narrowed to
    // nothing here and widened again afterwards, as an administrator would from its Reach tab.
    [TestMethod]
    public async Task AMachineActingForAMemberReachesOnlyWhatBothReach()
    {
        var agent = Core.Authorization.BuiltInServiceAccounts.AgentRunner;
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);
        var groupId = await CreateGroupAsync(token);

        var joined = await PlatformCalls.GraphQlAsync(
            token,
            AddMember,
            new { input = new { id = groupId, userId = Core.Authorization.GlobalAdminUser.Id } },
            TestContext.CancellationToken);

        PlatformCalls.AssertMade(joined);

        var narrowed = await PlatformCalls.GraphQlAsync(
            token,
            "mutation Narrow($input: RevokeServiceAccountOrganizationReachInput!) { revokeServiceAccountOrganizationReach(input: $input) { serviceAccount { id } errors { __typename ... on Error { message } } } }",
            new { input = new { id = agent.Id } },
            TestContext.CancellationToken);

        PlatformCalls.AssertMade(narrowed);

        try
        {
            // The grant first, then the subject token: what permits the exchange travels on the subject token.
            await PlatformCalls.SetConsentAsync(
                Core.Authorization.GlobalAdminUser.Id, agent.ClientId, granted: true, TestContext.CancellationToken);

            var exchanged = await LembosApp.Tokens.RequestAsync(
                LembosApp.Machine(agent.ClientId),
                TokenGrant.Exchange(
                    await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken),
                    TokenGrant.PlatformScope),
                TestContext.CancellationToken);

            Assert.IsTrue(exchanged.Issued, exchanged.Body);

            var refused = await CreateDomainOwnedByAsync(exchanged.AccessToken!, groupId);

            CollectionAssert.Contains(
                PlatformCalls.ErrorCodesOf(refused).ToList(),
                "FORBIDDEN",
                "The administrator reaches the group and the agent acting for them does not, so the write should be "
                + "refused: " + refused);

            var widened = await PlatformCalls.GraphQlAsync(
                token,
                ServiceAccountReach,
                new
                {
                    organization = new { id = agent.Id },
                    group = new { id = agent.Id, groupId },
                    grantOrganization = false,
                    grantGroup = true
                },
                TestContext.CancellationToken);

            PlatformCalls.AssertMade(widened);

            var admitted = await CreateDomainOwnedByAsync(exchanged.AccessToken!, groupId);

            PlatformCalls.AssertMade(admitted, "Both the administrator and the agent reach the group");
        }
        finally
        {
            var restored = await PlatformCalls.GraphQlAsync(
                token,
                ServiceAccountReach,
                new
                {
                    organization = new { id = agent.Id },
                    group = new { id = agent.Id, groupId },
                    grantOrganization = true,
                    grantGroup = false
                },
                CancellationToken.None);

            PlatformCalls.AssertMade(restored, "The agent runner's reach was not restored");
        }
    }
}
