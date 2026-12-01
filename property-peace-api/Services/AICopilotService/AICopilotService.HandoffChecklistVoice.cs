using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.LeaseTransitionChecklist;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    internal sealed record WrenHandoffChecklistTurn(WrenChatResponseDto Response, long? ChangedHandoffId = null);
    private static readonly Regex HandoffChecklistIntent = new(
        @"\b(?:mark|set|complete|finish|reopen|undo|uncomplete|change|update)\b.*\b(?:checklist|item|handoff|key|inspection|walkthrough|lease|utilities|tenant|document)\b|\b(?:mark|set)\b.*\b(?:complete|done|pending|not\s+applicable)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex HandoffDone = new(@"\b(?:complete|completed|done|finish(?:ed)?|mark(?:ed)?\s+(?:it\s+)?(?:off|complete))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex HandoffPending = new(@"\b(?:reopen|undo|uncomplete|pending|not\s+done)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex HandoffNotApplicable = new(@"\b(?:not\s+applicable|n\/?a)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MaintenanceActionSubject = new(@"\b(?:maintenance|ticket|work order)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>Handles a direct voice completion/reopen command for a handoff item already open in the landlord UI.</summary>
    private async Task<WrenHandoffChecklistTurn?> TryBuildHandoffChecklistItemTurnAsync(long organizationId, long userId,
        long? contextPropertyId, long? contextHandoffChecklistId, string rawInput, CancellationToken cancellationToken)
    {
        if (contextHandoffChecklistId is not > 0 || !HandoffChecklistIntent.IsMatch(rawInput) || MaintenanceActionSubject.IsMatch(rawInput)) return null;
        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.UpdateChecklistCondition, organizationId, userId, cancellationToken)).IsAvailable)
            return new(new() { Content = "You need property management access in this workspace to update that checklist item." });
        if (_handoffChecklists is null)
            return new(new() { Content = "Checklist updates are temporarily unavailable. Please try again." });

        var handoff = await _dataContext.LeaseTransitionChecklists.AsNoTracking()
            .Where(item => item.Id == contextHandoffChecklistId.Value && item.OrganizationId == organizationId &&
                item.LandlordId == userId && item.Property.OrganizationId == organizationId && !item.Property.IsDeleted &&
                (!contextPropertyId.HasValue || item.PropertyId == contextPropertyId.Value))
            .Select(item => new { item.Id, Items = item.Items.OrderBy(row => row.SortOrder)
                .Select(row => new { row.Key, row.Label, row.AllowNotApplicable }).ToList() })
            .SingleOrDefaultAsync(cancellationToken);
        if (handoff is null) return new(new() { Content = "That handoff checklist is not available for this property." });

        var targetStatus = HandoffNotApplicable.IsMatch(rawInput) ? ELeaseTransitionItemStatus.NotApplicable :
            HandoffPending.IsMatch(rawInput) ? ELeaseTransitionItemStatus.Pending :
            HandoffDone.IsMatch(rawInput) ? ELeaseTransitionItemStatus.Done : (ELeaseTransitionItemStatus?)null;
        if (!targetStatus.HasValue)
            return new(new() { Content = "Should I mark the checklist item complete, pending, or not applicable?" });

        var input = $" {NormalizeHandoffText(rawInput)} ";
        bool Contains(string value)
        {
            var normalized = NormalizeHandoffText(value);
            return normalized.Length > 0 && input.Contains($" {normalized} ", StringComparison.OrdinalIgnoreCase);
        }
        var matches = handoff.Items.Where(item => Contains(item.Label) || Contains(item.Key)).ToList();
        if (matches.Count == 0)
            return new(new() { Content = "Which handoff checklist item should I update? Say its name, for example, “mark key pickup complete.”" });
        if (matches.Count > 1)
            return new(new() { Content = "I found more than one matching checklist item. Please say the full item name." });
        var item = matches[0];
        if (targetStatus == ELeaseTransitionItemStatus.NotApplicable && !item.AllowNotApplicable)
            return new(new() { Content = $"{item.Label} cannot be marked not applicable. You can mark it complete or pending." });

        var result = await _handoffChecklists.UpdateItem(handoff.Id, item.Key, new UpdateLeaseTransitionChecklistItemDto
        {
            Status = targetStatus.Value
        });
        if (!result.Success)
            return new(new() { Content = string.IsNullOrWhiteSpace(result.Message) ? "I couldn’t update that checklist item. Please try again." : result.Message });
        var statusLabel = targetStatus.Value switch
        {
            ELeaseTransitionItemStatus.Done => "complete",
            ELeaseTransitionItemStatus.Pending => "pending",
            _ => "not applicable"
        };
        return new(new WrenChatResponseDto
        {
            Content = $"Got it. I marked {item.Label} as {statusLabel}.",
            ConversationTitle = "Handoff checklist"
        }, handoff.Id);
    }

    private static string NormalizeHandoffText(string value) => Regex.Replace(value, "[^a-z0-9]+", " ",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
}
