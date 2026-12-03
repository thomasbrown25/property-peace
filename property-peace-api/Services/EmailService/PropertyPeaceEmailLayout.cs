using System.Net;

namespace brownstone_hub_api.Services.EmailService;

internal static class PropertyPeaceEmailLayout
{
    internal const string LogoUrl = "https://propertypeace.io/images/logos/property-peace-dark.png";
    internal const string WebsiteUrl = "https://propertypeace.io";

    internal static string Render(string contentHtml, string? footerHtml = null) =>
        $"""
        <!DOCTYPE html>
        <html lang='en'>
        <head>
            <meta charset='utf-8'>
            <meta name='viewport' content='width=device-width, initial-scale=1.0'>
        </head>
        <body style='margin: 0; padding: 0; background-color: #f5f5f5;'>
            <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color: #f5f5f5;'>
                <tr>
                    <td align='center' style='padding: 20px 12px;'>
                        <!--[if mso]><table role='presentation' width='600' align='center' cellspacing='0' cellpadding='0' border='0'><tr><td><![endif]-->
                        <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='max-width: 600px; background-color: #ffffff; border-radius: 8px; overflow: hidden; box-shadow: 0 2px 8px rgba(0,0,0,0.1); font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Arial, sans-serif;'>
                            <tr>
                                <td align='center' style='padding: 24px 20px; background-color: #ffffff; border-bottom: 1px solid #D9E5DD;'>
                                    <img src='{LogoUrl}' alt='Property Peace' height='44' style='height: 44px; width: auto; display: block; margin: 0 auto;' />
                                </td>
                            </tr>
                            <tr>
                                <td style='padding: 36px 24px; background-color: #ffffff; color: #24343A; font-size: 15px; line-height: 1.6; overflow-wrap: anywhere;'>
                                    {contentHtml}
                                </td>
                            </tr>
                            <tr>
                                <td align='center' style='background-color: #102C29; color: #E1EFE8; padding: 28px 24px; text-align: center; font-size: 13px; line-height: 1.6;'>
                                    {footerHtml ?? FooterLink(WebsiteUrl, "Website")}
                                </td>
                            </tr>
                        </table>
                        <!--[if mso]></td></tr></table><![endif]-->
                    </td>
                </tr>
            </table>
        </body>
        </html>
        """;

    internal static string Heading(string text) =>
        $"<h1 style='margin: 0 0 16px; color: #102C29; font-size: 24px; line-height: 1.3;'>{WebUtility.HtmlEncode(text)}</h1>";

    internal static string Paragraph(string contentHtml) =>
        $"<p style='margin: 0 0 16px; color: #24343A; font-size: 15px; line-height: 1.6;'>{contentHtml}</p>";

    internal static string Button(string url, string text) =>
        $"<p style='margin: 0 0 16px;'><a href='{WebUtility.HtmlEncode(url)}' style='display: inline-block; background-color: #247568; color: #ffffff; padding: 12px 20px; border-radius: 6px; font-weight: 600; text-decoration: none;'>{WebUtility.HtmlEncode(text)}</a></p>";

    internal static string FooterNote(string contentHtml) =>
        $"<p style='margin: 0 0 8px; color: #E1EFE8; font-size: 12px; line-height: 1.6;'>{contentHtml}</p>";

    internal static string FooterLink(string url, string text) =>
        $"<a href='{WebUtility.HtmlEncode(url)}' style='color: #ffffff; text-decoration: underline;'>{WebUtility.HtmlEncode(text)}</a>";
}
