using Lembos.Mail;
using Lembos.Platform.Worker.Workflows.Notifications;
using MimeKit;

namespace Lembos.Platform.Worker.Tests.Workflows.Notifications;

/// <summary>A delivery as the message it is sent as (ADR019).</summary>
[TestClass]
public class NotificationMailTests
{
    private static OwedDelivery Delivery(string label, string severity) =>
        new(Guid.CreateVersion7(), new MailTo("runtime-squad@northwind.example"),
            "platform/helm-web-service 2.3.0 cannot be fetched",
            "Version 2.3.0's availability changed from available to not found",
            "/go?type=blueprint&id=x&version=2.3.0", "Pending", null,
            "You get this because this address receives failed checks for Runtime Squad.", label, severity);

    private static (string Html, string Text) Sent(OwedDelivery delivery)
    {
        var message = new MimeMessage { Body = NotificationActivities.NotificationMail(delivery, "https://portal.example.org/go") };
        return (message.HtmlBody ?? string.Empty, message.TextBody ?? string.Empty);
    }

    // Why: a failure and an approval looked the same as every other message from the platform, so a failed check
    // read like a newsletter until somebody got to its second line.
    [TestMethod]
    public void AFailure_IsFlaggedAsAnError_AboveItsHeading_AndInItsText()
    {
        var message = Sent(Delivery("Failed check", "Error"));

        Assert.Contains("Failed check", message.Html);
        Assert.Contains("class=\"lb-pill-error\"", message.Html);
        Assert.Contains($"background-color:{MailPalette.Light.Error}", message.Html);
        Assert.DoesNotContain("class=\"lb-pill-warning\"", message.Html);
        Assert.StartsWith("[Failed check] platform/helm-web-service", message.Text);
    }

    [TestMethod]
    public void AnApproval_IsFlaggedAsAWarning()
    {
        var message = Sent(Delivery("Plan approval", "Warning"));

        Assert.Contains("Plan approval", message.Html);
        Assert.Contains("class=\"lb-pill-warning\"", message.Html);
        Assert.Contains($"background-color:{MailPalette.Light.Warning}", message.Html);
        Assert.DoesNotContain("class=\"lb-pill-error\"", message.Html);
    }
}
