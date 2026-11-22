using System.Text;
using Lembos.Core.Execution;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Account email owed to the Worker: stored with the trigger that has it sent, and its link kept only protected.
/// </summary>
[TestClass]
public class AccountMailTests
{
    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection));
        services.AddScoped<IWorkflowTriggerWriter>(provider =>
            new ContextTriggerWriter(provider.GetRequiredService<ApplicationDbContext>()));

        _services = services.BuildServiceProvider();

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreated();
    }

    [TestCleanup]
    public void Teardown()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    private static readonly ApplicationUser Ada = new() { Id = Guid.CreateVersion7(), DisplayName = "Ada Lovelace", Email = "ada@example.test" };

    private async Task OweResetAsync(string link)
    {
        await using var scope = _services.CreateAsyncScope();
        await new AccountMail(
                scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
                scope.ServiceProvider.GetRequiredService<IWorkflowTriggerWriter>(),
                scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>(),
                NullLogger<AccountMail>.Instance)
            .SendPasswordResetLinkAsync(Ada, Ada.Email!, link);
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);

    // Why: a reset asked for is either owed or refused — the message and the trigger that has it sent are one commit
    // (ADR007), and the workflow is handed only the id, since its arguments are history anyone reading it sees.
    [TestMethod]
    public async Task AMessage_IsOwedWithTheTriggerThatSendsIt_ByIdAlone()
    {
        // When
        await OweResetAsync("https://identity.example.test/account/reset?code=SECRET");

        // Then
        await using var verify = NewContext();
        var mail = await verify.OutgoingMail.SingleAsync();
        Assert.AreEqual("ada@example.test", mail.To);
        Assert.AreEqual("Reset your password", mail.Subject);

        var trigger = await verify.WorkflowTriggers.SingleAsync();
        Assert.AreEqual(PlatformWorkflows.SendAccountMail, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.NotificationsQueue, trigger.TaskQueue);
        Assert.AreEqual($$"""{"MailId":"{{mail.Id}}"}""", trigger.Payload);
    }

    // Why: the link opens the account it names; stored readable, anyone who can read the table could use it.
    [TestMethod]
    public async Task TheLink_IsStoredOnlyProtected_AndReadBackWhole()
    {
        // When
        await OweResetAsync("https://identity.example.test/account/reset?code=SECRET");

        // Then
        await using var verify = NewContext();
        var mail = await verify.OutgoingMail.SingleAsync();
        Assert.DoesNotContain("SECRET", mail.ProtectedBody);

        var body = Encoding.UTF8.GetString(AccountMail.Body(_services.GetRequiredService<IDataProtectionProvider>(), mail));
        Assert.Contains("code=SECRET", body);
    }

    // Why: ASP.NET Identity hands the link HTML-encoded and the template encodes it again for HTML; kept twice, the
    // browser opens "&amp;token=" and the link opens nothing — an invitation nobody could accept.
    [TestMethod]
    public async Task ALinkHandedEncoded_IsEncodedOnceInTheHtml_AndPlainInTheText()
    {
        // When — as ForgotPassword hands it
        await OweResetAsync(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(
            "https://identity.example.test/account/reset?userId=ada&code=SECRET"));

        // Then
        await using var verify = NewContext();
        var body = Encoding.UTF8.GetString(
            AccountMail.Body(_services.GetRequiredService<IDataProtectionProvider>(), await verify.OutgoingMail.SingleAsync()));
        using var message = new MimeKit.MimeMessage { Body = MimeKit.MimeEntity.Load(new MemoryStream(Encoding.UTF8.GetBytes(body))) };
        var text = message.TextBody!;
        var html = message.HtmlBody!;

        Assert.Contains("reset?userId=ada&code=SECRET", text);
        Assert.Contains("reset?userId=ada&amp;code=SECRET", html);
        Assert.DoesNotContain("&amp;amp;", html);
    }

    // Why: a message left behind — sent while Identity could not be told, or never sent — would keep a link past the day
    // it opens anything.
    [TestMethod]
    public async Task OwingAMessage_PrunesThoseOlderThanTheirLinks()
    {
        // Given
        await using (var seed = NewContext())
        {
            seed.OutgoingMail.Add(new OutgoingMail
            {
                Id = Guid.CreateVersion7(),
                To = "old@example.test",
                Subject = "Reset your password",
                ProtectedBody = "-",
                CreatedAt = DateTime.UtcNow - AccountMail.Kept - TimeSpan.FromMinutes(1)
            });
            await seed.SaveChangesAsync();
        }

        // When
        await OweResetAsync("https://identity.example.test/account/reset?code=NEW");

        // Then
        await using var verify = NewContext();
        Assert.AreEqual("ada@example.test", (await verify.OutgoingMail.SingleAsync()).To);
    }

    private sealed class ContextTriggerWriter(ApplicationDbContext context) : IWorkflowTriggerWriter
    {
        public void Enqueue(WorkflowTrigger trigger) => context.WorkflowTriggers.Add(trigger);
    }
}
