using System.Net;
using brownstone_hub_api.Config;
using brownstone_hub_api.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace brownstone_hub_api.Services.EmailService
{
    /// <summary>
    /// Service for formatting email messages using templates based on notification type
    /// </summary>
    public class EmailTemplateService
    {
        private static readonly string DefaultHtmlBody = RenderNotification("{Title}", "{Message}");

        // Older deployments and gitignored development settings can still supply these stock HTML templates.
        private const string LegacyHtmlBeforeFooter = "<!DOCTYPE html><html><head><meta charset='utf-8'><style>"
            + "body { font-family: Arial, sans-serif; line-height: 1.6; color: #333; } "
            + ".container { max-width: 600px; margin: 0 auto; padding: 20px; } "
            + ".header { background-color: #1976d2; color: white; padding: 20px; text-align: center; } "
            + ".content { background-color: #f9f9f9; padding: 20px; margin-top: 20px; } ";
        private const string LegacyHtmlAfterFooter = "</style></head><body><div class='container'><div class='header'><h1>Property Peace</h1></div>"
            + "<div class='content'><h2>{Title}</h2><p>{Message}</p></div><div class='footer'><p>This is an automated notification from Property Peace.</p>"
            + "<p>You can manage your notification preferences in your account settings.</p></div></div></body></html>";
        private const string LegacyDefaultHtmlBody = LegacyHtmlBeforeFooter
            + ".footer { margin-top: 20px; padding: 10px; background-color: #102C29; text-align: center; color: #E1EFE8; font-size: 12px; }"
            + LegacyHtmlAfterFooter;
        private const string LegacyDevelopmentHtmlBody = LegacyHtmlBeforeFooter
            + ".footer { margin-top: 20px; padding: 10px; text-align: center; color: #666; font-size: 12px; }"
            + LegacyHtmlAfterFooter;

        private readonly ILogger<EmailTemplateService> _logger;
        private readonly Dictionary<ENotificationType, EmailTemplate> _templates;
        private readonly IConfiguration? _configuration;

        public EmailTemplateService(
            ILogger<EmailTemplateService> logger,
            IOptions<EmailTemplateSettings>? templateSettings = null,
            IConfiguration? configuration = null)
        {
            _logger = logger;
            _configuration = configuration;
            _templates = InitializeTemplates(templateSettings?.Value);
        }

        /// <summary>
        /// Formats email subject, HTML body, and plain text body using the appropriate template for the notification type
        /// </summary>
        public (string subject, string htmlBody, string plainTextBody) FormatEmail(
            ENotificationType type,
            string title,
            string message,
            Dictionary<string, string>? additionalData = null)
        {
            try
            {
                if (!_templates.TryGetValue(type, out var template))
                {
                    // Fallback to default template if no specific template exists
                    template = GetDefaultTemplate();
                }

                var subject = ReplaceVariables(template.Subject ?? "{Title}", title, message, additionalData);
                var htmlBody = template.HtmlBody is null or LegacyDefaultHtmlBody or LegacyDevelopmentHtmlBody || template.HtmlBody == DefaultHtmlBody
                    ? RenderNotification(title, message)
                    : ReplaceVariables(template.HtmlBody, title, message, additionalData)
                        .Replace("{LogoUrl}", PropertyPeaceEmailLayout.LogoUrl);
                var plainTextBody = ReplaceVariables(template.PlainTextBody ?? message, title, message, additionalData);

                return (subject, htmlBody, plainTextBody);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error formatting email message for type {Type}", type);
                return (title ?? "Notification", RenderNotification(title ?? "", message ?? ""), message ?? "");
            }
        }

        /// <summary>
        /// Replaces template variables with actual values
        /// </summary>
        private string ReplaceVariables(string template, string title, string message, Dictionary<string, string>? additionalData)
        {
            var result = template
                .Replace("{Title}", title ?? "")
                .Replace("{Message}", message ?? "");

            // Replace additional data if provided
            if (additionalData != null)
            {
                foreach (var kvp in additionalData)
                {
                    result = result.Replace($"{{{kvp.Key}}}", kvp.Value ?? "");
                }
            }

            return result;
        }

        /// <summary>
        /// Initializes email templates from configuration or defaults
        /// </summary>
        private Dictionary<ENotificationType, EmailTemplate> InitializeTemplates(EmailTemplateSettings? settings)
        {
            var templates = new Dictionary<ENotificationType, EmailTemplate>();

            // Use configured templates if provided, otherwise use defaults
            templates[ENotificationType.Payment] = settings?.Payment ?? GetDefaultPaymentTemplate();
            templates[ENotificationType.Rent] = settings?.Rent ?? GetDefaultRentTemplate();
            templates[ENotificationType.Maintenance] = settings?.Maintenance ?? GetDefaultMaintenanceTemplate();
            templates[ENotificationType.Lease] = settings?.Lease ?? GetDefaultLeaseTemplate();
            templates[ENotificationType.Message] = settings?.Message ?? GetDefaultMessageTemplate();
            templates[ENotificationType.Expense] = settings?.Expense ?? GetDefaultExpenseTemplate();

            _logger.LogInformation("Email templates initialized. Using {Source} templates",
                settings != null ? "configured" : "default");

            return templates;
        }

        /// <summary>
        /// Gets the default template structure
        /// </summary>
        private EmailTemplate GetDefaultTemplate()
        {
            return new EmailTemplate
            {
                Subject = "{Title}",
                HtmlBody = DefaultHtmlBody,
                PlainTextBody = "{Message}"
            };
        }

        private static string RenderNotification(string title, string message)
        {
            var content = PropertyPeaceEmailLayout.Heading(title)
                + PropertyPeaceEmailLayout.Paragraph(WebUtility.HtmlEncode(message ?? "").ReplaceLineEndings("<br>"));
            var footer = PropertyPeaceEmailLayout.FooterNote("This is an automated notification from Property Peace.")
                + PropertyPeaceEmailLayout.FooterNote("You can manage your notification preferences in your account settings.")
                + PropertyPeaceEmailLayout.FooterLink(PropertyPeaceEmailLayout.WebsiteUrl, "Website");
            return PropertyPeaceEmailLayout.Render(content, footer);
        }

        /// <summary>
        /// Gets default template for Payment notifications
        /// </summary>
        private EmailTemplate GetDefaultPaymentTemplate()
        {
            return new EmailTemplate
            {
                Subject = "Payment Received",
                HtmlBody = DefaultHtmlBody,
                PlainTextBody = "Payment Received: {Message}"
            };
        }

        /// <summary>
        /// Gets default template for Rent notifications
        /// </summary>
        private EmailTemplate GetDefaultRentTemplate()
        {
            return new EmailTemplate
            {
                Subject = "{Title}",
                HtmlBody = DefaultHtmlBody,
                PlainTextBody = "{Title}: {Message}"
            };
        }

        /// <summary>
        /// Gets default template for Maintenance notifications
        /// </summary>
        private EmailTemplate GetDefaultMaintenanceTemplate()
        {
            return new EmailTemplate
            {
                Subject = "New Maintenance Request - Property Peace",
                HtmlBody = DefaultHtmlBody,
                PlainTextBody = "New Maintenance Request: {Message}"
            };
        }

        /// <summary>
        /// Gets default template for Lease notifications
        /// </summary>
        private EmailTemplate GetDefaultLeaseTemplate()
        {
            return new EmailTemplate
            {
                Subject = "Lease Alert - Property Peace",
                HtmlBody = DefaultHtmlBody,
                PlainTextBody = "Lease Alert: {Message}"
            };
        }

        /// <summary>
        /// Gets default template for Message notifications
        /// </summary>
        private EmailTemplate GetDefaultMessageTemplate()
        {
            return new EmailTemplate
            {
                Subject = "{Title} - Property Peace",
                HtmlBody = DefaultHtmlBody,
                PlainTextBody = "{Title}: {Message}"
            };
        }

        /// <summary>
        /// Gets default template for Expense notifications
        /// </summary>
        private EmailTemplate GetDefaultExpenseTemplate()
        {
            return new EmailTemplate
            {
                Subject = "Expense Alert - Property Peace",
                HtmlBody = DefaultHtmlBody,
                PlainTextBody = "Expense Alert: {Message}"
            };
        }

        /// <summary>
        /// Updates a template for a specific notification type
        /// </summary>
        public void UpdateTemplate(ENotificationType type, EmailTemplate template)
        {
            if (template == null)
            {
                _logger.LogWarning("Attempted to set null template for type {Type}", type);
                return;
            }

            _templates[type] = template;
            _logger.LogInformation("Updated email template for type {Type}", type);
        }

        /// <summary>
        /// Gets the current template for a notification type
        /// </summary>
        public EmailTemplate GetTemplate(ENotificationType type)
        {
            return _templates.TryGetValue(type, out var template)
                ? template
                : GetDefaultTemplate();
        }

        /// <summary>
        /// Gets all templates
        /// </summary>
        public Dictionary<ENotificationType, EmailTemplate> GetAllTemplates()
        {
            return new Dictionary<ENotificationType, EmailTemplate>(_templates);
        }
    }
}

