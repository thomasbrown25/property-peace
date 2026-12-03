using System.Text.Json;
using brownstone_hub_api.Config;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Services.EmailService;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace brownstone_hub_api.Tests.Services.Email;

public sealed class NotificationEmailThemeTests
{
    [Fact]
    public void Shipped_notification_templates_use_the_welcome_email_theme()
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(FindSettingsFile("appsettings.json")));
        var templates = settings.RootElement.GetProperty("EmailTemplates").Deserialize<EmailTemplateSettings>();
        var service = new EmailTemplateService(NullLogger<EmailTemplateService>.Instance, Options.Create(templates!));
        var alertTypes = new[]
        {
            ENotificationType.Lease, ENotificationType.Payment, ENotificationType.Rent,
            ENotificationType.Maintenance, ENotificationType.Message, ENotificationType.Expense
        };

        foreach (var type in alertTypes)
        {
            const string title = "Lease Expiring Soon";
            const string message = "Lease for Oak & Pine <Unit A> expires in 30 days on 12/31/2026";
            var (subject, html, plainText) = service.FormatEmail(type, title, message);

            Assert.Contains("property-peace-dark.png", html);
            Assert.Contains("role='presentation'", html);
            Assert.Contains("background-color: #102C29", html);
            Assert.Contains(title, html);
            Assert.Contains("Oak &amp; Pine &lt;Unit A&gt;", html);
            Assert.Contains("notification preferences", html);
            Assert.DoesNotContain("{LogoUrl}", html);
            Assert.Contains(message, plainText);

            if (type == ENotificationType.Lease)
                Assert.Equal("Lease Alert - Property Peace", subject);
        }
    }

    [Theory]
    [InlineData(".footer { margin-top: 20px; padding: 10px; background-color: #102C29; text-align: center; color: #E1EFE8; font-size: 12px; }")]
    [InlineData(".footer { margin-top: 20px; padding: 10px; text-align: center; color: #666; font-size: 12px; }")]
    public void Legacy_stock_html_from_existing_configuration_uses_the_welcome_email_theme(string footerStyle)
    {
        var config = new EmailTemplateSettings
        {
            Lease = new EmailTemplate
            {
                Subject = "Lease Alert - Property Peace",
                PlainTextBody = "Lease Alert: {Message}",
                HtmlBody = "<!DOCTYPE html><html><head><meta charset='utf-8'><style>"
                    + "body { font-family: Arial, sans-serif; line-height: 1.6; color: #333; } "
                    + ".container { max-width: 600px; margin: 0 auto; padding: 20px; } "
                    + ".header { background-color: #1976d2; color: white; padding: 20px; text-align: center; } "
                    + ".content { background-color: #f9f9f9; padding: 20px; margin-top: 20px; } "
                    + footerStyle + "</style></head><body><div class='container'><div class='header'><h1>Property Peace</h1></div>"
                    + "<div class='content'><h2>{Title}</h2><p>{Message}</p></div><div class='footer'><p>This is an automated notification from Property Peace.</p>"
                    + "<p>You can manage your notification preferences in your account settings.</p></div></div></body></html>"
            }
        };
        var service = new EmailTemplateService(NullLogger<EmailTemplateService>.Instance, Options.Create(config));

        var (_, html, _) = service.FormatEmail(ENotificationType.Lease, "Lease Expires Today", "Lease for Oak & Pine expires today");

        Assert.Contains("role='presentation'", html);
        Assert.Contains("property-peace-dark.png", html);
        Assert.Contains("Oak &amp; Pine expires today", html);
        Assert.DoesNotContain("#1976d2", html);
    }

    [Fact]
    public void Lease_template_can_still_be_overridden_explicitly()
    {
        var config = new EmailTemplateSettings
        {
            Lease = new EmailTemplate
            {
                Subject = "Custom {Title}",
                HtmlBody = "<p>{Message}</p>",
                PlainTextBody = "Custom {Message}"
            }
        };
        var service = new EmailTemplateService(NullLogger<EmailTemplateService>.Instance, Options.Create(config));

        Assert.Equal(("Custom Lease notice", "<p>Expires today</p>", "Custom Expires today"),
            service.FormatEmail(ENotificationType.Lease, "Lease notice", "Expires today"));
    }

    private static string FindSettingsFile(string settingsFile)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "property-peace-api", settingsFile);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException(settingsFile);
    }
}
