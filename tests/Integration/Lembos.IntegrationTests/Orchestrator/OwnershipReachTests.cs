using System.Text.Json;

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
}
