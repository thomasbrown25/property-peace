using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    internal const string ChecklistConditionDraftKey = "_checklistConditionDraft";
    internal static readonly JsonSerializerOptions ChecklistConditionDraftJson = new(JsonSerializerDefaults.Web);

    private const RegexOptions ChecklistConditionOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant |
        RegexOptions.NonBacktracking;
    private static readonly Regex ChecklistWalkIntent = new(
        @"\b(?:start|begin|walk|go through|continue|review)\b.*\b(?:condition\s*(?:report|checklist)|inspection|checklist)\b",
        ChecklistConditionOptions);
    private static readonly Regex ChecklistConditionIntent = new(
        @"\b(?:mark|set|change|update|record|note|log)\b.*\b(?:condition|clean(?:ing)?|paint(?:ing)?|repair|replac(?:e|ing)|good|excellent|poor|damaged|broken|improvement)\b",
        ChecklistConditionOptions);
    private static readonly Regex ConditionAnswer = new(@"^\s*(?:(?:it\s+)?(?:needs?|looks?|seems?)\b|it(?:['’]s|\s+is)\b)", ChecklistConditionOptions);
    private static readonly Regex Yes = new(@"^\s*(?:yes|yeah|yep|sure|please|okay|ok)(?:,?\s+please)?[.!?\s]*$", ChecklistConditionOptions);
    private static readonly Regex No = new(@"^\s*(?:(?:no|nope|not now)(?:,?\s+thanks)?|(?:no,?\s+)?skip(?:\s+(?:it|the\s+photo))?|don't|do not)[.!?\s]*$", ChecklistConditionOptions);
    private static readonly Regex PhotoUploaded = new(@"^\s*(?:photo|image)\s+(?:was\s+)?uploaded\b[.!?\s]*$", ChecklistConditionOptions);

    internal sealed record WrenChecklistConditionDraft(long ChecklistId, long? ItemId, string Awaiting,
        DateTime ExpiresAtUtc, long StartedByMessageId, string? RequestedCondition = null);
    internal sealed record WrenChecklistConditionTurn(WrenChatResponseDto Response,
        WrenChecklistConditionDraft? Draft = null, WrenChecklistPhotoDto? Photo = null);
    private sealed record ChecklistVoiceReport(long Id, long PropertyId, string Title, ETenantDocumentType Type);
    private sealed record ChecklistVoiceItem(long Id, string Name, string? Category, string? Condition, int SortOrder);
    private sealed record ParsedCondition(string Value, string Label);

    internal static WrenChecklistConditionDraft? ReadChecklistConditionDraft(string? json)
    {
        if (string.IsNullOrEmpty(json) || !json.Contains(ChecklistConditionDraftKey, StringComparison.Ordinal)) return null;
        try
        {
            using var receipt = JsonDocument.Parse(json);
            return receipt.RootElement.TryGetProperty(ChecklistConditionDraftKey, out var state) &&
                state.Deserialize<WrenChecklistConditionDraft>(ChecklistConditionDraftJson) is { } draft &&
                draft.ExpiresAtUtc > DateTime.UtcNow ? draft : null;
        }
        catch (JsonException) { return null; }
    }

    internal async Task<WrenChecklistConditionTurn?> TryBuildChecklistConditionTurnAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, long? contextPropertyId, long? contextChecklistId,
        string rawInput, WrenChecklistConditionDraft? previousDraft, CancellationToken cancellationToken)
    {
        var condition = ParseCondition(rawInput);
        var explicitConditionIntent = ChecklistWalkIntent.IsMatch(rawInput) || ChecklistConditionIntent.IsMatch(rawInput);
        var isPhotoReply = previousDraft is { Awaiting: "photo" or "photo-upload" } &&
            (Yes.IsMatch(rawInput) || No.IsMatch(rawInput) || PhotoUploaded.IsMatch(rawInput));
        var continuesConditionQuestion = previousDraft is { Awaiting: "condition" } && (condition != null || ConditionAnswer.IsMatch(rawInput));
        var isItemReply = previousDraft is { Awaiting: "item" } && rawInput.Length <= 80;
        var isWorkflowIntent = explicitConditionIntent || isPhotoReply || continuesConditionQuestion || isItemReply;
        // A condition word such as "good" is ordinary language unless Wren just asked the
        // inspection question. Likewise, a pending inspection must not swallow a new task.
        if (!isWorkflowIntent) return null;

        static WrenChecklistConditionTurn Reply(string content, WrenChecklistConditionDraft? draft = null,
            WrenChecklistPhotoDto? photo = null) => new(new WrenChatResponseDto
        {
            Content = content,
            ConversationTitle = "Condition report"
        }, draft, photo);

        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.UpdateChecklistCondition,
                organizationId, userId, cancellationToken)).IsAvailable)
            return Reply("You need property management access in this workspace to update a condition report.");

        // A named item update wins over a prior photo prompt. This lets a landlord keep walking
        // without having to explicitly dismiss every photo offer.
        if (!explicitConditionIntent && previousDraft is { Awaiting: "photo" or "photo-upload", ItemId: > 0 } photoDraft)
        {
            var photoItem = await GetChecklistVoiceItemAsync(organizationId, photoDraft.ChecklistId, photoDraft.ItemId.Value,
                cancellationToken);
            if (photoItem is null) return Reply("That condition-report item is no longer available. Tell me which item to update.");
            if (Yes.IsMatch(rawInput))
                return Reply($"Use the upload button to add a photo for {ChecklistItemLabel(photoItem)}. I’ll continue after the upload.",
                    photoDraft with { Awaiting = "photo-upload", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30) },
                    new WrenChecklistPhotoDto(photoDraft.ChecklistId, photoItem.Id, ChecklistItemLabel(photoItem)));
            if (No.IsMatch(rawInput) || PhotoUploaded.IsMatch(rawInput))
                return await AskForNextChecklistItemAsync(organizationId, photoDraft.ChecklistId, userMessageId, cancellationToken,
                    PhotoUploaded.IsMatch(rawInput) ? "Let’s continue." : "Okay, I’ll skip the photo.", photoItem.Category);
            return Reply($"Would you like to add a photo for {ChecklistItemLabel(photoItem)}? Say yes to upload one, or no to continue.", photoDraft);
        }

        var report = await ResolveChecklistVoiceReportAsync(organizationId, conversation, contextPropertyId,
            contextChecklistId ?? previousDraft?.ChecklistId, cancellationToken);
        if (report.Error != null) return Reply(report.Error);
        if (report.Report is null) return Reply("Open a condition report, or tell me which property’s condition report you want to update.");

        if (ChecklistWalkIntent.IsMatch(rawInput) && condition is null)
            return await AskForNextChecklistItemAsync(organizationId, report.Report.Id, userMessageId, cancellationToken,
                $"Let’s walk through {report.Report.Title}.");

        var items = await GetChecklistVoiceItemsAsync(organizationId, report.Report.Id, cancellationToken);
        var item = FindChecklistItem(rawInput, items);
        if (item is null && continuesConditionQuestion && !explicitConditionIntent && previousDraft?.ItemId is long pendingId)
            item = items.SingleOrDefault(candidate => candidate.Id == pendingId);
        if (item is null)
        {
            if (isItemReply && !explicitConditionIntent) return null;
            return Reply("Which room and item should I update? For example, say “mark the master bedroom wall as needing cleaning.”",
                new WrenChecklistConditionDraft(report.Report.Id, null, "item", DateTime.UtcNow.AddMinutes(30), userMessageId, condition?.Label));
        }
        if (condition is null && isItemReply && previousDraft?.RequestedCondition is { } requestedCondition)
            condition = ParseCondition(requestedCondition);
        if (condition is null)
            return Reply($"How is {ChecklistItemLabel(item)}? You can say good, needs improvement, needs cleaning, needs painting, needs repair, or needs replacing.",
                new WrenChecklistConditionDraft(report.Report.Id, item.Id, "condition", DateTime.UtcNow.AddMinutes(30), userMessageId));

        var changed = await _dataContext.ChecklistItems
            .Where(candidate => candidate.Id == item.Id && candidate.ChecklistId == report.Report.Id &&
                candidate.Checklist.OrganizationId == organizationId && candidate.Checklist.PropertyId == report.Report.PropertyId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(candidate => candidate.Condition, condition.Value)
                .SetProperty(candidate => candidate.IsChecked, true)
                .SetProperty(candidate => candidate.CheckedAt, DateTime.UtcNow),
                cancellationToken);
        if (changed != 1) return Reply("That condition-report item is no longer available. Please reopen the report and try again.");

        var itemLabel = ChecklistItemLabel(item);
        return Reply($"Got it — I marked {itemLabel} as {condition.Label}. Would you like to take a photo for this?",
            new WrenChecklistConditionDraft(report.Report.Id, item.Id, "photo", DateTime.UtcNow.AddMinutes(30), userMessageId),
            new WrenChecklistPhotoDto(report.Report.Id, item.Id, itemLabel));
    }

    private async Task<WrenChecklistConditionTurn> AskForNextChecklistItemAsync(long organizationId, long checklistId,
        long userMessageId, CancellationToken cancellationToken, string prefix, string? room = null)
    {
        var uncheckedItems = (await GetChecklistVoiceItemsAsync(organizationId, checklistId, cancellationToken))
            .Where(item => string.IsNullOrWhiteSpace(item.Condition)).ToList();
        var next = (room == null ? null : uncheckedItems.FirstOrDefault(item => item.Category == room)) ?? uncheckedItems.FirstOrDefault();
        if (next is null)
            return new WrenChecklistConditionTurn(new WrenChatResponseDto
            {
                Content = $"{prefix} All items in this condition report are recorded.",
                ConversationTitle = "Condition report"
            });
        return new WrenChecklistConditionTurn(new WrenChatResponseDto
        {
            Content = $"{prefix} How is {ChecklistItemLabel(next)}?",
            ConversationTitle = "Condition report"
        }, new WrenChecklistConditionDraft(checklistId, next.Id, "condition", DateTime.UtcNow.AddMinutes(30), userMessageId));
    }

    private async Task<(ChecklistVoiceReport? Report, string? Error)> ResolveChecklistVoiceReportAsync(long organizationId,
        WrenConversation conversation, long? contextPropertyId, long? contextChecklistId, CancellationToken cancellationToken)
    {
        var savedFocus = conversation.PropertyId.HasValue ? null : await ReadPropertyFocusAsync(conversation, cancellationToken);
        var expectedPropertyId = contextPropertyId ?? conversation.PropertyId ?? savedFocus?.PropertyId;
        var query = _dataContext.Checklists.AsNoTracking().Where(checklist => checklist.OrganizationId == organizationId &&
            (checklist.ChecklistType == ETenantDocumentType.ConditionReport || checklist.ChecklistType == ETenantDocumentType.MoveInChecklist ||
             checklist.ChecklistType == ETenantDocumentType.MoveOutChecklist));
        if (contextChecklistId is > 0)
        {
            var contextual = await query.Where(checklist => checklist.Id == contextChecklistId.Value)
                .Select(checklist => new ChecklistVoiceReport(checklist.Id, checklist.PropertyId, checklist.Title, checklist.ChecklistType))
                .SingleOrDefaultAsync(cancellationToken);
            if (contextual is null) return (null, "That condition report is not available in this workspace.");
            if (expectedPropertyId.HasValue && contextual.PropertyId != expectedPropertyId.Value)
                return (null, "That condition report belongs to a different property. Open the property you mean, then try again.");
            return (contextual, null);
        }
        if (!expectedPropertyId.HasValue) return (null, null);
        var candidates = await query.Where(checklist => checklist.PropertyId == expectedPropertyId.Value)
            .OrderBy(checklist => checklist.IsCompleted).ThenByDescending(checklist => checklist.UpdatedAt)
            .ThenByDescending(checklist => checklist.Id)
            .Take(2).Select(checklist => new ChecklistVoiceReport(checklist.Id, checklist.PropertyId, checklist.Title, checklist.ChecklistType))
            .ToListAsync(cancellationToken);
        return candidates.Count switch
        {
            0 => (null, "I couldn’t find a condition report for this property."),
            1 => (candidates[0], null),
            _ => (null, "There’s more than one condition report for this property. Open the one you want to update, then ask again.")
        };
    }

    private Task<List<ChecklistVoiceItem>> GetChecklistVoiceItemsAsync(long organizationId, long checklistId,
        CancellationToken cancellationToken) => _dataContext.ChecklistItems.AsNoTracking()
        .Where(item => item.ChecklistId == checklistId && item.Checklist.OrganizationId == organizationId)
        .OrderBy(item => item.SortOrder).ThenBy(item => item.Id)
        .Select(item => new ChecklistVoiceItem(item.Id, item.Name, item.Category, item.Condition, item.SortOrder))
        .ToListAsync(cancellationToken);

    private Task<ChecklistVoiceItem?> GetChecklistVoiceItemAsync(long organizationId, long checklistId, long itemId,
        CancellationToken cancellationToken) => _dataContext.ChecklistItems.AsNoTracking()
        .Where(item => item.Id == itemId && item.ChecklistId == checklistId && item.Checklist.OrganizationId == organizationId)
        .Select(item => new ChecklistVoiceItem(item.Id, item.Name, item.Category, item.Condition, item.SortOrder))
        .SingleOrDefaultAsync(cancellationToken);

    private static ChecklistVoiceItem? FindChecklistItem(string rawInput, IReadOnlyList<ChecklistVoiceItem> items)
    {
        var input = $" {NormalizeChecklistText(rawInput)} ";
        bool Contains(string value) => !string.IsNullOrWhiteSpace(value) &&
            input.Contains($" {NormalizeChecklistText(value)} ", StringComparison.Ordinal);
        bool MatchesName(ChecklistVoiceItem item) => Contains(item.Name) ||
            item.Name.Split([" & ", " and "], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(Contains);
        var labeled = items.Where(item => item.Category is { } room && Contains(room) && MatchesName(item)).ToList();
        if (labeled.Count > 0) return labeled.Count == 1 ? labeled[0] : null;
        if (items.Any(item => item.Category is { } room && Contains(room))) return null;
        var names = items.Where(MatchesName).ToList();
        return names.Count == 1 ? names[0] : null;
    }

    private static ParsedCondition? ParseCondition(string value)
    {
        if (Regex.IsMatch(value, @"\b(?:no|not|never|doesn['’]t|don['’]t)\s+(?:need\w*\s+)?(?:clean\w*|paint\w*|repair\w*|replac\w*|good|damaged)\b", ChecklistConditionOptions))
            return null;
        if (Regex.IsMatch(value, @"\bspot\s+clean(?:ing)?\b", ChecklistConditionOptions))
            return new("NSC", "Needs Spot Cleaning");
        if (Regex.IsMatch(value, @"\b(?:need(?:s|ing)?\s+clean(?:ing)?|clean(?:ing)?\s+needed)\b", ChecklistConditionOptions))
            return new("NC", "Needs Cleaning");
        if (Regex.IsMatch(value, @"\bspot\s+paint(?:ing)?\b", ChecklistConditionOptions))
            return new("NSP", "Needs Spot Painting");
        if (Regex.IsMatch(value, @"\b(?:need(?:s|ing)?\s+paint(?:ing)?|paint(?:ing)?\s+needed)\b", ChecklistConditionOptions))
            return new("NP", "Needs Painting");
        if (Regex.IsMatch(value, @"\bneed(?:s|ing)?\s+improvement\b", ChecklistConditionOptions))
            return new("NI", "Needs Improvement");
        if (Regex.IsMatch(value, @"\b(?:need(?:s|ing)?\s+repair(?:ing)?|poor|damaged|broken)\b", ChecklistConditionOptions))
            return new("NR", "Needs Repair");
        if (Regex.IsMatch(value, @"\b(?:need(?:s|ing)?\s+replac(?:e|ing|ement)|replace(?:ment)?\s+needed)\b", ChecklistConditionOptions))
            return new("RP", "Needs Replacing");
        if (Regex.IsMatch(value, @"\b(?:good|excellent|looks?\s+fine|no\s+issues?)\b", ChecklistConditionOptions))
            return new("Good", "Good");
        return null;
    }

    private static string ChecklistItemLabel(ChecklistVoiceItem item) => string.IsNullOrWhiteSpace(item.Category)
        ? item.Name : $"{item.Category} {item.Name}";

    private static string NormalizeChecklistText(string? value)
    {
        var normalized = Regex.Replace(value ?? string.Empty, "[^a-z0-9]+", " ", RegexOptions.IgnoreCase).Trim().ToLowerInvariant();
        normalized = normalized.Replace("primary bedroom", "master bedroom", StringComparison.Ordinal);
        return Regex.Replace(normalized, @"\b(wall|floor|window|sink|door|ceiling|drawer|cabinet|outlet|fixture)s\b", "$1");
    }
}
