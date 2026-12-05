using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Expense;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string ExpenseListingDraftKey = "_expenseListingDraft";
    private static readonly Regex RecordExpenseIntent = new(
        @"\b(?:record|log|add)\b[^.!?]{0,80}\bexpense\b|^\s*i\s+spent\s+\$?\s*\d",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PublishListingIntent = new(@"\bpublish\b[^.!?]{0,100}\blisting\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ListingPropertyTarget = WorkflowInput(@"\blisting\s+(?:for|at|in|on)\s+\S");
    private static readonly Regex ExpenseAmountInput = WorkflowInput(@"(?:[-−]\s*)?(?:\$\s*(?<value>-?\d[\d,]*(?:\.\d{1,2})?)|\b(?<value>-?\d[\d,]*(?:\.\d{1,2})?)\s+dollars?\b)(?![\d,.]\d)");
    private static readonly Regex ExpenseDateInput = WorkflowInput(@"\b(?<date>today|yesterday|\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}/\d{4})\b");
    private static readonly Regex ExpenseCategoryInput = WorkflowInput(@"\b(?:category(?:\s+is)?|under|categorized\s+as)\s+(?<value>[a-z][a-z &-]{1,60}?)(?=\s+(?:today|yesterday|on\s+\d|at|for)\b|[,.!?]|$)");
    private static readonly Regex ExpenseNameInput = WorkflowInput(@"\b(?:called|named|description(?:\s+is)?|for|on)\s+(?<value>.+?)(?=\s+(?:(?:for|at)\s+\[PROPERTY\]|today|yesterday|\d{4}-|on\s+\d|category|under|categorized)\b|[.!?]|$)");
    private static readonly Regex WorkflowCancel = WorkflowInput(@"^\s*(?:cancel|stop|never\s*mind|forget it)(?:\s+(?:the|this|that)\s+(?:draft|expense|listing))?[.!?]*\s*$");
    private static readonly Regex RecentListingChoice = WorkflowInput(@"\b(?:latest|newest|most recent|last)\b");
    private static readonly Regex NumericListingChoice = WorkflowInput(@"\blisting\s+(?:number\s+|#\s*)?(?<id>[1-9][0-9]*)\b");
    private static readonly Regex UnpaidExpense = WorkflowInput(@"\b(?:unpaid|not\s+paid|bill\s+due)\b");

    private sealed record WrenExpenseListingDraft(string Action, long? PropertyId, string Awaiting, DateTime ExpiresAt,
        string? Name = null, string? Category = null, decimal? Amount = null, DateTime? Date = null, bool IsPaid = true);
    private sealed record WrenExpenseListingTurn(WrenChatResponseDto Response, WrenExpenseListingDraft? Draft = null,
        WrenActionConfirmation? Confirmation = null, string?[]? DisplayValues = null);
    private sealed record WorkflowListing(long Id, long PropertyId, string PropertyName, string? Unit, string? Number,
        EListingStatus Status, DateTime? UpdatedAt, bool? Free, bool? Premium);

    private static Regex WorkflowInput(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static WrenExpenseListingDraft? ReadExpenseListingDraft(string? json)
    {
        if (json == null || !json.Contains(ExpenseListingDraftKey, StringComparison.Ordinal)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(ExpenseListingDraftKey, out var state) &&
                state.Deserialize<WrenExpenseListingDraft>() is { } draft && draft.ExpiresAt > DateTime.UtcNow ? draft : null;
        }
        catch (JsonException) { return null; }
    }

    private async Task<WrenExpenseListingTurn?> TryBuildExpenseListingTurnAsync(WrenConversation conversation, long userMessageId,
        long? pagePropertyId, long? pageListingId, DateTime localToday, string input,
        WrenExpenseListingDraft? previousDraft, CancellationToken cancellationToken)
    {
        var newAction = RecordExpenseIntent.IsMatch(input) ? WrenActionTypes.RecordExpense :
            PublishListingIntent.IsMatch(input) ? WrenActionTypes.PublishListing : null;
        if (newAction == null && previousDraft == null) return null;
        if (ViewNavigationIntent.IsMatch(input) || PageOpeningRequest.IsMatch(input)) return null;
        if (newAction == null && WorkflowCancel.IsMatch(input)) return CommerceReply("I discarded the draft.");

        var draft = newAction == null ? previousDraft! : new WrenExpenseListingDraft(newAction, null, "", DateTime.UtcNow.AddMinutes(30));
        var publishing = draft.Action == WrenActionTypes.PublishListing;
        if (_maintenanceCommands == null || (publishing ? _listingPublication == null : _expenseService == null))
            return publishing ? ListingPublicationUnavailable() : CommerceReply("The expense recording tool is not available yet.");
        if (!(await AuthorizeWrenActionAsync(draft.Action, conversation.OrganizationId, conversation.UserId, cancellationToken)).IsAvailable)
            return CommerceReply("Your workspace access does not allow that change through Wren.");

        var mention = await FindNamedPropertyMentionAsync(conversation.OrganizationId, null, input, cancellationToken);
        if (mention is { Properties.Count: > 1 }) return publishing ? ListingPublicationUnavailable() :
            CommerceReply("Which property should I use? Say its full name or street address.", draft);
        var namedId = mention?.Properties[0].Id;
        if (conversation.PropertyId.HasValue && namedId.HasValue && namedId != conversation.PropertyId)
            return publishing ? ListingPublicationUnavailable() :
                CommerceReply("This chat is scoped to a different property. Open the property you named and choose it before making the change.");
        var scoped = conversation.PropertyId ?? namedId ?? draft.PropertyId ?? pagePropertyId ??
            (await ReadPropertyFocusAsync(conversation, cancellationToken))?.PropertyId;
        draft = draft with { PropertyId = scoped, ExpiresAt = DateTime.UtcNow.AddMinutes(30) };
        if (publishing)
        {
            if (namedId == null && ListingPropertyTarget.IsMatch(input)) return ListingPublicationUnavailable();
            var listingContext = namedId.HasValue && namedId != pagePropertyId ? null : pageListingId;
            return await PrepareListingPublicationAsync(conversation, userMessageId, listingContext, input, draft, cancellationToken);
        }

        var dateMatches = ExpenseDateInput.Matches(input);
        var amountMatches = ExpenseAmountInput.Matches(input);
        var amountText = amountMatches.Count == 1 ? (amountMatches[0].Value.StartsWith('-') || amountMatches[0].Value.StartsWith('−')
                ? "-1" : amountMatches[0].Groups["value"].Value) :
            draft.Awaiting == "amount" && decimal.TryParse(input, NumberStyles.Number, CultureInfo.InvariantCulture, out _) ? input : null;
        var namedText = mention?.ModelInput ?? input;
        var category = ExpenseCategoryInput.Match(namedText);
        var description = ExpenseNameInput.Match(namedText);
        draft = draft with
        {
            Amount = amountMatches.Count > 1 ? null : decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount : draft.Amount,
            Date = dateMatches.Count == 1 ? ReadExpenseDate(dateMatches[0].Groups["date"].Value, localToday) :
                dateMatches.Count == 0 ? draft.Date : null,
            Category = category.Success ? category.Groups["value"].Value.Trim() : draft.Awaiting == "category" && !namedText.Contains('[', StringComparison.Ordinal) ? input.Trim().TrimEnd('.') : draft.Category,
            Name = description.Success && !description.Groups["value"].Value.Contains('[', StringComparison.Ordinal)
                ? description.Groups["value"].Value.Trim() : draft.Awaiting == "name" && !namedText.Contains('[', StringComparison.Ordinal) ? input.Trim().TrimEnd('.') : draft.Name,
            IsPaid = UnpaidExpense.IsMatch(input) ? false : draft.IsPaid
        };

        if (!scoped.HasValue)
            return CommerceReply("Which property is the expense for? Say its name or street address.", draft with { Awaiting = "property" });
        var property = await ReadablePropertyViews(conversation.OrganizationId, scoped).SingleOrDefaultAsync(cancellationToken);
        if (property == null) return CommerceReply("That property is unavailable. Which property should I use?", draft with { PropertyId = null, Awaiting = "property" });
        if (draft.Amount is not (> 0 and <= 10_000_000m))
            return CommerceReply("How much was the expense? Give me a single amount greater than zero.", draft with { Awaiting = "amount" });
        if (draft.Date == null || draft.Date > localToday.Date)
            return CommerceReply("What date was the expense incurred? You can say today, yesterday, or a date like 2026-11-30.", draft with { Awaiting = "date" });
        if (string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Length > 200)
            return CommerceReply("What was the expense for? Give me a short description.", draft with { Awaiting = "name" });
        if (string.IsNullOrWhiteSpace(draft.Category) || draft.Category.Length > 100)
            return CommerceReply("Which category should I use? For example, Repairs, Cleaning, Utilities, or Other.", draft with { Awaiting = "category" });

        var propertyName = SafeMaintenanceLabel(property.Name, true) ?? "the selected property";
        var preview = $"Record {draft.Amount.Value:C2} for {draft.Name}, under {draft.Category}, at {propertyName} on {draft.Date.Value:MMMM d, yyyy}. Mark it {(draft.IsPaid ? "paid" : "unpaid")}.";
        return CommerceConfirmation(conversation, userMessageId, draft.Action, draft, "Record expense", preview, [propertyName]);
    }

    private async Task<WrenExpenseListingTurn> PrepareListingPublicationAsync(WrenConversation conversation, long userMessageId,
        long? pageListingId, string input, WrenExpenseListingDraft draft, CancellationToken cancellationToken)
    {
        var number = NumericListingChoice.Match(input);
        var listingId = number.Success && long.TryParse(number.Groups["id"].Value, out var parsed) ? parsed : pageListingId;
        var newest = RecentListingChoice.IsMatch(input);
        if (!listingId.HasValue && !draft.PropertyId.HasValue && !newest) return ListingPublicationUnavailable();
        var candidates = await ReadWorkflowListings(conversation.OrganizationId, draft.PropertyId)
            .Where(listing => !listingId.HasValue || listing.Id == listingId)
            .OrderByDescending(listing => listing.CreatedAt).ThenByDescending(listing => listing.Id).Take(newest ? 1 : 5)
            .Select(listing => new WorkflowListing(listing.Id, listing.PropertyId, listing.Property.Name, listing.Unit!.Name,
                listing.ListingNumber, listing.Status, listing.UpdatedAt, listing.SyndicateToFreeSites, listing.SyndicateToPremiumSites))
            .ToListAsync(cancellationToken);
        if (candidates is not [var selected]) return ListingPublicationUnavailable();
        if (selected.Status == EListingStatus.Active) return CommerceReply("That listing is already published.");
        var property = SafeMaintenanceLabel(selected.PropertyName, true) ?? "the selected property";
        var unit = SafeMaintenanceLabel(selected.Unit);
        var preview = $"Publish the listing for {property}{(unit == null ? "" : $", {unit}")}.";
        if (selected.Free == true || selected.Premium == true) preview += " This will use the listing’s eligible external publishing destinations as well.";
        return CommerceConfirmation(conversation, userMessageId, draft.Action, selected, "Publish listing", preview, [property, unit]);
    }

    private IQueryable<Listing> ReadWorkflowListings(long organizationId, long? propertyId) =>
        _dataContext.Listings.AsNoTracking().Where(listing => listing.OrganizationId == organizationId &&
            listing.Property.OrganizationId == organizationId && !listing.Property.IsDeleted &&
            (!propertyId.HasValue || listing.PropertyId == propertyId));

    private static DateTime? ReadExpenseDate(string input, DateTime today) => input.ToLowerInvariant() switch
    {
        "today" => today.Date,
        "yesterday" => today.Date.AddDays(-1),
        _ => DateTime.TryParseExact(input, ["yyyy-M-d", "M/d/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.Date : null
    };

    private static WrenExpenseListingTurn CommerceReply(string text, WrenExpenseListingDraft? draft = null) =>
        new(new WrenChatResponseDto
        {
            Content = text,
            ConversationTitle = draft?.Action == WrenActionTypes.RecordExpense ? "Record expense" : string.Empty
        }, draft);

    private static WrenExpenseListingTurn ListingPublicationUnavailable() => new(new WrenChatResponseDto
    {
        Content = "I can’t publish a listing here without one verified listing. Open the listing in Property Peace to publish it.",
        ConversationTitle = "Listing publication"
    });

    private static WrenExpenseListingTurn CommerceConfirmation<T>(WrenConversation conversation, long userMessageId,
        string action, T payload, string label, string preview, string?[] displayValues) => new(
        new WrenChatResponseDto { Content = preview, ConversationTitle = label }, Confirmation: new WrenActionConfirmation
        {
            OrganizationId = conversation.OrganizationId, UserId = conversation.UserId, ConversationId = conversation.Id,
            RequestedByMessageId = userMessageId, ActionType = action, FriendlyLabel = label,
            ActionPayloadJson = JsonSerializer.Serialize(payload, MaintenanceConfirmationJson), ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        }, DisplayValues: displayValues);

    private static string? ExpenseListingOperation(string action) => action switch
    {
        WrenActionTypes.RecordExpense => "wren.expense.record",
        WrenActionTypes.PublishListing => "wren.listing.publish",
        _ => null
    };

    private async Task<MaintenanceApiResult<long>> ExecuteExpenseListingMutationAsync(WrenActionConfirmation snapshot, CancellationToken cancellationToken)
    {
        var current = await ClaimMaintenanceConfirmationAsync(snapshot, cancellationToken);
        var conversation = await _dataContext.WrenConversations.AsNoTracking().SingleOrDefaultAsync(item => item.Id == current.ConversationId &&
            item.OrganizationId == current.OrganizationId && item.UserId == current.UserId && !item.IsArchived, cancellationToken);
        if (conversation == null) throw WorkflowScopeChanged();

        if (current.ActionType == WrenActionTypes.RecordExpense)
        {
            var expense = JsonSerializer.Deserialize<WrenExpenseListingDraft>(current.ActionPayloadJson, MaintenanceConfirmationJson);
            if (expense is not { PropertyId: > 0, Amount: > 0 and <= 10_000_000m, Date: not null,
                    Name.Length: > 0 and <= 200, Category.Length: > 0 and <= 100 } || _expenseService == null ||
                conversation.PropertyId.HasValue && conversation.PropertyId != expense.PropertyId)
                throw WorkflowScopeChanged();
            var landlord = await _dataContext.Properties.AsNoTracking().Where(item => item.Id == expense.PropertyId &&
                item.OrganizationId == current.OrganizationId && !item.IsDeleted).Select(item => (long?)item.LandlordId)
                .SingleOrDefaultAsync(cancellationToken);
            if (!landlord.HasValue) throw WorkflowScopeChanged();
            var result = await _expenseService.AddExpense(new AddExpenseDto
            {
                PropertyId = expense.PropertyId.Value, LandlordId = landlord.Value, Name = expense.Name, Category = expense.Category,
                Amount = expense.Amount.Value, ExpenseDate = expense.Date.Value, IsPaid = expense.IsPaid,
                PaidDate = expense.IsPaid ? expense.Date : null
            });
            if (!result.Success || result.Data == null)
                throw new MaintenanceConfirmationRejection("failed", "expense_rejected", "The expense could not be recorded. Review the details and ask Wren to prepare it again.");
            FinalizeMaintenanceConfirmation(current, "completed", "completed", "Expense recorded.");
            return MaintenanceApiResult<long>.Success(result.Data.Id);
        }

        var listing = JsonSerializer.Deserialize<WorkflowListing>(current.ActionPayloadJson, MaintenanceConfirmationJson);
        if (listing == null || _listingPublication == null || conversation.PropertyId.HasValue && conversation.PropertyId != listing.PropertyId)
            throw WorkflowScopeChanged();
        var unchanged = await ReadWorkflowListings(current.OrganizationId, listing.PropertyId).AnyAsync(item => item.Id == listing.Id &&
            item.UpdatedAt == listing.UpdatedAt && item.Status == listing.Status && item.SyndicateToFreeSites == listing.Free &&
            item.SyndicateToPremiumSites == listing.Premium, cancellationToken);
        if (!unchanged)
            throw new MaintenanceConfirmationRejection("failed", "listing_changed", "That listing changed after you reviewed it. Ask Wren to prepare a fresh preview.");
        var published = await _listingPublication.PublishAsync(listing.Id, current.UserId, current.OrganizationId);
        if (!published.Success)
            throw new MaintenanceConfirmationRejection("failed", "publication_rejected", "The listing could not be published. Review its required fields and publishing settings.");
        FinalizeMaintenanceConfirmation(current, "completed", "completed", "Listing published.");
        return MaintenanceApiResult<long>.Success(listing.Id);
    }

    private static MaintenanceConfirmationRejection WorkflowScopeChanged() => new("failed", "invalid_scope",
        "That record is unavailable in this chat. Review the property and ask Wren to prepare the change again.");
}
