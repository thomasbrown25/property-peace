using System.Text.RegularExpressions;
using brownstone_hub_api.Models;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private static readonly Regex CancelWrenDraft = new(
        @"^\s*(?:(?:hey[, ]+)?wren[, ]+)?(?:actually[, ]+)?(?:please\s+)?
        (?:never\s*mind\b|forget\s+it\b
          |cancel(?:\s+(?:(?:that|this|the|my)\s+)?(?:(?:rent\s+)?payment|draft|expense|renewal|listing|message|email|request)\b
                   |\s+(?:that|this|it)\s*(?:[,.!?;:\p{Pd}]|$)|\s*(?:[,.!?;:\p{Pd}]|$))
          |stop(?:\s+(?:drafting|recording|renewing|publishing|sending)\b
                 |\s+(?:(?:that|this|the)\s+)?(?:draft|action)\b
                 |\s+(?:that|this|it)\s*(?:[,.!?;:\p{Pd}]|$)|\s*(?:[,.!?;:\p{Pd}]|$))
          |(?:do\s+not|don['’]t)\s+(?:record|log|add|create|renew|extend|publish|draft|send|edit|update|change|apply|submit|save|delete|remove|assign|mark|proceed|continue|do\s+it)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace | RegexOptions.NonBacktracking);

    private async Task<int> DiscardPendingWrenConfirmationsAsync(WrenConversation conversation, CancellationToken cancellationToken)
    {
        var pending = _dataContext.WrenActionConfirmations.Where(confirmation =>
            confirmation.ConversationId == conversation.Id && confirmation.OrganizationId == conversation.OrganizationId &&
            confirmation.UserId == conversation.UserId && confirmation.Status == "pending");
        var now = DateTime.UtcNow;
        const string reason = "This action was discarded in the conversation.";
        if (_dataContext.Database.IsRelational())
            return await pending.ExecuteUpdateAsync(update => update.SetProperty(confirmation => confirmation.Status, "declined")
                .SetProperty(confirmation => confirmation.ResolvedAt, now)
                .SetProperty(confirmation => confirmation.ResolutionMessage, reason), cancellationToken);

        var confirmations = await pending.ToListAsync(cancellationToken);
        foreach (var confirmation in confirmations)
        {
            confirmation.Status = "declined";
            confirmation.ResolvedAt = now;
            confirmation.ResolutionMessage = reason;
        }
        return confirmations.Count;
    }
}
