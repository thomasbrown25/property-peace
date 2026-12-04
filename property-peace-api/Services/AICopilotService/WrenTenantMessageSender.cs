using System.Net;
using brownstone_hub_api.Services.EmailService;
using brownstone_hub_api.Services.SmsService;

namespace brownstone_hub_api.Services.AICopilotService;

/// <summary>
/// Delivers the one exact, tenant-scoped message approved in a Wren confirmation.
/// The caller owns the durable at-most-once boundary and must never retry after a
/// submission outcome becomes unknown.
/// </summary>
public interface IWrenTenantMessageSender
{
    Task<WrenTenantMessageSubmission> SendAsync(WrenTenantMessageSendRequest request, CancellationToken cancellationToken = default);
}

public sealed record WrenTenantMessageSendRequest(
    long OrganizationId,
    long TenantId,
    string Channel,
    string Destination,
    string Message,
    string IdempotencyToken);

public sealed record WrenTenantMessageSubmission(
    WrenTenantMessageSubmissionStatus Status,
    string? Provider = null,
    string? ProviderReference = null,
    string? ErrorCode = null)
{
    public static WrenTenantMessageSubmission Accepted(string? provider, string? reference) =>
        new(WrenTenantMessageSubmissionStatus.Accepted, provider, reference);
    public static WrenTenantMessageSubmission Failed(string? code = null) =>
        new(WrenTenantMessageSubmissionStatus.Failed, ErrorCode: code);
    public static WrenTenantMessageSubmission Unknown(string? code = null) =>
        new(WrenTenantMessageSubmissionStatus.Unknown, ErrorCode: code);
}

public enum WrenTenantMessageSubmissionStatus
{
    Accepted,
    Failed,
    Unknown
}

/// <summary>
/// Direct, single-channel adapter. It deliberately does not call the legacy
/// collections follow-up service, which may select recipients and rewrite copy.
/// </summary>
public sealed class WrenTenantMessageSender(ISmsService smsService, IEmailService emailService) : IWrenTenantMessageSender
{
    internal const int SmsMessageLimit = 1600;
    internal const string EmailSubject = "Message from Property Peace";

    public async Task<WrenTenantMessageSubmission> SendAsync(WrenTenantMessageSendRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Channel == "sms")
        {
            if (request.Message.Length > SmsMessageLimit) return WrenTenantMessageSubmission.Failed("sms_message_too_long");
            var result = await smsService.SubmitSmsAsync(request.Destination, request.Message, cancellationToken,
                idempotencyToken: request.IdempotencyToken);
            if (result.Accepted) return WrenTenantMessageSubmission.Accepted(result.Provider, result.ProviderMessageId);
            return result.ErrorCode == SmsSubmissionResult.UnknownOutcomeErrorCode
                ? WrenTenantMessageSubmission.Unknown(result.ErrorCode) : WrenTenantMessageSubmission.Failed(result.ErrorCode);
        }

        if (request.Channel == "email")
        {
            var html = "<p>" + WebUtility.HtmlEncode(request.Message).Replace("\n", "<br />") + "</p>";
            var result = await emailService.SubmitEmailAsync(request.Destination, EmailSubject, html,
                request.Message, cancellationToken: cancellationToken, idempotencyToken: request.IdempotencyToken);
            if (result.Accepted) return WrenTenantMessageSubmission.Accepted(result.Provider, result.ProviderMessageId);
            return result.ErrorCode == EmailSubmissionResult.UnknownOutcomeErrorCode
                ? WrenTenantMessageSubmission.Unknown(result.ErrorCode) : WrenTenantMessageSubmission.Failed(result.ErrorCode);
        }

        return WrenTenantMessageSubmission.Failed("unsupported_channel");
    }
}
