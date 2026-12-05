using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private static readonly Regex TenantDraftSendRequest = new(
        @"^(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:send|preview)\s+(?:it|(?:this|that|the)\s+(?:(?:tenant\s+)?(?:draft|message)))\b(?<channel>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex TenantDraftSendChannel = new(
        @"^\s*(?:(?:by|via|as|over)\s+)?(?<channel>email|sms|text(?:\s+message)?)\s*[.!?]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private sealed record TenantMessagePreviewTurn(WrenChatResponseDto Response, WrenActionConfirmation? Confirmation = null);

    private async Task<TenantMessagePreviewTurn?> TryPrepareTenantMessageAsync(WrenConversation conversation, long userMessageId,
        long? currentPropertyId, string input, TenantMessageDraft? draft, IEnumerable<string?> sensitiveValues,
        CancellationToken cancellationToken)
    {
        var request = TenantDraftSendRequest.Match(input);
        var channelRequest = TenantDraftSendChannel.Match(request.Success ? request.Groups["channel"].Value : input);
        if (!request.Success && (draft == null || !channelRequest.Success)) return null;

        if (draft is not { TenantId: > 0 })
            return new(new() { Content = "Which tenant should I draft for, and what should the message say?" });

        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.SendTenantMessage, conversation.OrganizationId,
            conversation.UserId, cancellationToken)).IsAvailable || _tenantMessageSender == null)
            return new(new() { Content = "Sending tenant messages is unavailable for your current workspace access. Draft only. Nothing was sent." });

        if (!channelRequest.Success)
            return new(new() { Content = "Which one channel should I use for this draft, email or text message?" });

        if (conversation.PropertyId is { } pinned && pinned != draft.PropertyId ||
            currentPropertyId is { } current && current != draft.PropertyId)
            return new(new() { Content = "This draft is for a different property. Open that property or start a new draft. Nothing was sent." });

        var channel = channelRequest.Groups["channel"].Value.Equals("email", StringComparison.OrdinalIgnoreCase) ? "email" : "sms";
        var target = await ReadTenantMessageTargetAsync(conversation.OrganizationId, draft.PropertyId, draft.LeaseId,
            draft.TenantId, cancellationToken);
        if (target is null || target.Name != draft.RecipientName || string.IsNullOrWhiteSpace(target.Destination(channel)))
            return new(new() { Content = "I couldn’t verify that contact channel for this tenant. Nothing was sent." });

        TenantMessageRentFacts? rentFacts = null;
        if (draft.IsRentFollowUp)
        {
            rentFacts = await ReadTenantMessageRentFactsAsync(conversation.OrganizationId, draft.PropertyId, draft.LeaseId, draft.TenantId);
            if (rentFacts == null || rentFacts.Overdue != draft.CurrentRentBalance)
                return new(new() { Content = "The rent details changed or couldn’t be verified. Review a new draft. Nothing was sent." });
        }

        var channelLabel = channel == "sms" ? "text message" : "email";
        var subject = channel == "email" ? $"\nSubject: {WrenTenantMessageSender.EmailSubject}" : "";
        var preview = $"To {draft.RecipientName} by {channelLabel}.{subject}\n\n{draft.Message}";
        var response = new WrenChatResponseDto { Content = preview, ConversationTitle = "Tenant message preview" };
        var result = WrenDataBoundary.SanitizeResponse(response, sensitiveValues, [draft.RecipientName, draft.PropertyLabel]);
        if (string.IsNullOrWhiteSpace(draft.Message) || draft.Message.Length > (channel == "sms" ? SmsMessageLimit : EmailMessageLimit) ||
            result.WasTruncated || !string.Equals(response.Content, preview, StringComparison.Ordinal))
            return new(new() { Content = "I couldn’t show the complete draft for that channel. Edit the draft before preparing it again. Nothing was sent." });

        var confirmation = CreateTenantMessageConfirmation(conversation.OrganizationId, conversation.UserId, conversation.Id,
            userMessageId, new(draft.TenantId, draft.LeaseId, draft.PropertyId, channel, draft.Message,
                FingerprintTenantTarget(target, channel), rentFacts));
        return new(response, confirmation);
    }
}
