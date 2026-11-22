using Bunit;
using Bunit.Rendering;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using MudBlazor;
using CredentialPage = Lembos.Portal.Components.Platform.Credentials.Detail;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A credential's checks on its page: each use says how it was last answered, and its checks are its Activity.</summary>
[TestClass]
public sealed class CredentialCheckTests : PortalTestContext
{
    private static readonly Guid CredentialId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000c1");
    private static readonly DateTimeOffset Made = new(2026, 11, 6, 9, 0, 0, TimeSpan.Zero);

    private IRenderedComponent<ContainerFragment> Render()
    {
        Holding(PermissionNames.InfrastructureCredentialsRead);

        Answers[typeof(IGetCredentialResult)] = Stub.Of<IGetCredentialResult>(new
        {
            Credential = Stub.Of<IGetCredential_Credential_HttpsTokenCredential>(new
            {
                Id = CredentialId,
                Name = "github-token",
                Namespace = "platform",
                QualifiedName = "platform/github-token",
                Type = "HttpsToken",
                Origin = Stub.Of<IGetCredential_Credential_Origin_PortalOrigin>(new { IsEditable = true }),
                CanBeChecked = true,
                // Its identity was answered by the running check; nothing has answered for its source access yet.
                IdentityCheck = Stub.For<IGetCredential_Credential>("IdentityCheck", new
                {
                    VerificationStatus = VerificationStatus.Reachable,
                    AuthenticatedAs = "lembos-bot"
                }),
                SourceAccess = Stub.ListFor<IGetCredential_Credential>("SourceAccess", new
                {
                    SourceType = "Git",
                    UrlPrefixes = new[] { "https://github.com/acme" },
                    CheckRequestedAt = (DateTimeOffset?)Made.AddSeconds(-5)
                })
            })
        });

        Render<MudPopoverProvider>();

        Navigation.NavigateTo(EntityTypes.Credentials.HrefFor(CredentialId));
        var page = Render(builder =>
        {
            builder.OpenComponent<CredentialPage>(0);
            builder.AddComponentParameter(1, nameof(EntityDetailPageBase<object>.Id), CredentialId);
            builder.CloseComponent();
        });
        page.WaitForAssertion(() => Assert.Contains("platform/github-token", page.Markup));

        return page;
    }

    // Why: a check of the credential is announced on the credential, and its Activity re-reads its rows from that. A
    // page that let go of the credential would leave the list of its checks as it was when the page opened.
    [TestMethod]
    public void ThePage_FollowsTheCredential_AndListsItsChecksAsItsActivity()
    {
        var page = Render();

        Assert.Contains(ActivityKey.Entity(CredentialId), ActivityHub.Followed);
        Assert.IsTrue(page.FindAll(".mud-tab").Any(tab => tab.TextContent.Contains("Activity")));
    }

    // Why: one check answers every use; a use already answered shows its answer while the check goes on to the rest,
    // and the one still being answered says so rather than repeating its last answer.
    [TestMethod]
    public void OnlyAUseStillBeingAnswered_SaysChecking()
    {
        var page = Render();

        Assert.AreEqual(1, page.FindAll(".check-chip").Count(chip => chip.TextContent.Contains("Checking…")));
    }
}
