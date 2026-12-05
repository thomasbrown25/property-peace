using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const RegexOptions PaymentInputOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex PaymentWriteIntent = new(
        @"^\s*(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:(?:(?:can|could|would|will)\s+(?:you|we)|let['’]?s|let\s+us)\s+)?(?:please\s+)?(?:go\s+ahead\s+and\s+)?(?<verb>record|add|log|enter|update|change|edit|correct|delete|remove|void)\b(?<body>[^!?\r\n]{0,80}\bpayment\b.*)$",
        PaymentInputOptions);
    private static readonly Regex AdditionalPaymentCommand = new(
        @"(?:[;.!?]|\band\b)\s+(?:please\s+)?(?:record|add|log|enter|update|change|edit|correct|delete|remove|void)\b[^!?\r\n]{0,80}\bpayment\b",
        PaymentInputOptions);
    private static readonly Regex PaymentIdReference = new(
        @"\b(?:payment|receipt)\s*(?:number|id)?\s*#?\s*(?<id>[1-9][0-9]*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex LeaseIdReference = new(
        @"\blease\s*(?:number|id)?\s*#?\s*(?<id>[1-9][0-9]*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PaymentAmount = new(
        @"\$\s*(?<amount>[0-9][0-9,.]*)", PaymentInputOptions);
    private static readonly Regex SpokenPaymentAmount = new(
        @"\b(?<amount>[0-9][0-9,.]*)\s*(?:dollars|bucks|usd)\b", PaymentInputOptions);
    private static readonly Regex BarePaymentAmount = new(
        @"^\s*(?<amount>[0-9][0-9,.]*)\s*[.!?]*\s*$", PaymentInputOptions);
    private static readonly Regex ValidPaymentAmount = new(
        @"^(?:[0-9]{1,8}|[0-9]{1,3}(?:,[0-9]{3})+)\b(?:\.[0-9]{1,2})?$", PaymentInputOptions);
    private static readonly Regex PaymentDate = new(
        @"\b(?:on|dated)\s+(?<date>\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}/\d{4})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex BarePaymentDate = new(
        @"^\s*(?<date>\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}/\d{4})\s*[.!?]*\s*$", PaymentInputOptions);
    private static readonly Regex RelativePaymentDate = new(
        @"\b(?<date>today|yesterday)|\b(?<days>[0-9]{1,3})\s+days?\s+ago\b|\blast\s+(?<weekday>Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday)\b", PaymentInputOptions);
    private static readonly Regex SpokenPaymentDate = new(
        @"\b(?<month>January|February|March|April|May|June|July|August|September|October|November|December)\s+(?<day>\d{1,2})(?:st|nd|rd|th)?(?:,?\s+(?<year>\d{4}))?\b", PaymentInputOptions);
    private static readonly Regex PaymentReferenceInput = new(
        @"\b(?:reference|check)\s*(?:number|no\.?|#)?\s*(?<reference>[A-Za-z0-9][A-Za-z0-9 -]{0,90})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PaymentDateToken = new(@"\b(?:on\s+[0-9]|dated\s+\S)", PaymentInputOptions);
    private static readonly Regex CancelPaymentDraft = new(
        @"^\s*(?:never\s+mind|cancel(?:\s+(?:(?:the|this|that)\s+)?(?:payment|draft))?|stop(?:\s+drafting)?|forget\s+it)[.!?\s]*$", PaymentInputOptions);
    private static readonly Regex LatestLeaseReference = new(
        @"\b(?:latest|most\s+recent|newest|last)\s+(?:created\s+)?lease\b", PaymentInputOptions);
    private static readonly Regex ActiveLeaseReference = new(
        @"\b(?:the\s+)?(?:current|active)\s+lease\b", PaymentInputOptions);
    private static readonly Regex LatestPaymentReference = new(
        @"\b(?:latest|most\s+recent|newest|last)\s+(?:rent\s+)?payment\b", PaymentInputOptions);
    private static readonly Regex DemonstrativePaymentReference = new(
        @"\b(?:this|that|the\s+last)\s+(?:rent\s+)?payment\b", PaymentInputOptions);
    private const string PaymentDraftKey = "_paymentDraft";
    private static readonly JsonSerializerOptions PaymentDraftJson = new(JsonSerializerDefaults.Web);

    private sealed record WrenPaymentTurn(WrenChatResponseDto Response, WrenActionConfirmation? Confirmation = null,
        string?[]? DisplayValues = null, WrenPaymentDraft? Draft = null,
        WrenRecordPaymentPreviewDto? RecordPaymentPreview = null);
    private sealed record WrenPaymentDraft(string ActionType, long? LeaseId, long? PaymentId, decimal? Amount,
        DateTime? PaymentDate, string? Reference, string Awaiting, DateTime ExpiresAtUtc, long StartedByMessageId, long? PropertyId = null);
    private sealed record PaymentMutationPayload(string Kind, long? LeaseId, long? PaymentId, decimal? Amount,
        DateTime? PaymentDate, string? Reference, decimal? ExpectedAmount, DateTime? ExpectedPaymentDate,
        string? ExpectedReference, string? ExpectedMethod, string? ExpectedStatus, long? ExpectedCreatedByUserId);
    private sealed record PaymentMutationResult(long? PaymentId, long? LeaseId);
    private sealed record PaymentLeaseTarget(long Id, long PropertyId, string PropertyName, string UnitName,
        string? LeaseName, bool IsActive);

    private static string? PaymentConfirmationOperation(string actionType) => actionType switch
    {
        WrenActionTypes.CreateRentPayment => "wren.payment.manual.create",
        WrenActionTypes.UpdateRentPayment => "wren.payment.manual.update",
        WrenActionTypes.DeleteRentPayment => "wren.payment.manual.delete",
        _ => null
    };

    private static WrenPaymentDraft? ReadPaymentDraft(string? json)
    {
        if (string.IsNullOrEmpty(json) || !json.Contains(PaymentDraftKey, StringComparison.Ordinal)) return null;
        try
        {
            using var receipt = JsonDocument.Parse(json);
            return receipt.RootElement.TryGetProperty(PaymentDraftKey, out var state) &&
                state.Deserialize<WrenPaymentDraft>(PaymentDraftJson) is { } draft && draft.ExpiresAtUtc > DateTime.UtcNow
                ? draft : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool CanHandlePaymentTurn(string rawInput, WrenPaymentDraft? previousDraft)
    {
        if (PaymentWriteIntent.IsMatch(rawInput)) return true;
        if (previousDraft is null) return false;
        if (CancelPaymentDraft.IsMatch(rawInput)) return true;

        // A draft must not claim every subsequent chat turn. In particular, closing the
        // payment review leaves its last draft in history until the next response, so a
        // new maintenance request or another unrelated task must be allowed to route
        // normally instead of being treated as a payment field.
        return previousDraft.Awaiting switch
        {
            "lease" => LeaseIdReference.IsMatch(rawInput) || LatestLeaseReference.IsMatch(rawInput) ||
                ActiveLeaseReference.IsMatch(rawInput) || IsBareLeaseChoice(rawInput),
            "payment" => PaymentIdReference.IsMatch(rawInput) || LatestPaymentReference.IsMatch(rawInput) ||
                DemonstrativePaymentReference.IsMatch(rawInput),
            "amount" => PaymentAmount.IsMatch(rawInput) || SpokenPaymentAmount.IsMatch(rawInput) ||
                BarePaymentAmount.IsMatch(rawInput),
            "date" => PaymentDate.IsMatch(rawInput) || RelativePaymentDate.IsMatch(rawInput) ||
                SpokenPaymentDate.IsMatch(rawInput) || BarePaymentDate.IsMatch(rawInput),
            "fields" => PaymentAmount.IsMatch(rawInput) || SpokenPaymentAmount.IsMatch(rawInput) ||
                PaymentDate.IsMatch(rawInput) || RelativePaymentDate.IsMatch(rawInput) ||
                SpokenPaymentDate.IsMatch(rawInput) || BarePaymentAmount.IsMatch(rawInput) ||
                BarePaymentDate.IsMatch(rawInput) || PaymentReferenceInput.IsMatch(rawInput),
            _ => false
        };
    }

    private static bool IsBareLeaseChoice(string rawInput) =>
        !MatchMaintenanceCreateIntent(rawInput).Success && !RecordExpenseIntent.IsMatch(rawInput) &&
        !PublishListingIntent.IsMatch(rawInput) && !LeaseCreateIntent.IsMatch(rawInput) &&
        !LeaseRenewIntent.IsMatch(rawInput) &&
        Regex.IsMatch(rawInput, @"^\s*[\p{L}\p{Nd}][\p{L}\p{Nd} .,'’-]{0,100}\s*[.!?]*\s*$",
            PaymentInputOptions);

    private Task<WrenPaymentTurn?> TryBuildPaymentMutationAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, string rawInput, WrenPaymentDraft? previousDraft,
        DateTime localToday, long? contextPropertyId, long? contextLeaseId, CancellationToken cancellationToken) =>
        TryBuildPaymentMutationAsync(organizationId, userId, conversation, userMessageId, rawInput, previousDraft,
            localToday, contextPropertyId, contextLeaseId, recentPaymentId: null, cancellationToken: cancellationToken);

    private async Task<WrenPaymentTurn?> TryBuildPaymentMutationAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, string rawInput, WrenPaymentDraft? previousDraft,
        DateTime localToday, long? contextPropertyId, long? contextLeaseId, long? recentPaymentId,
        CancellationToken cancellationToken)
    {
        var command = PaymentWriteIntent.Match(rawInput);
        if (!command.Success && previousDraft is null) return null;
        if (CancelPaymentDraft.IsMatch(rawInput) && previousDraft is not null)
            return Reply("Okay, I’ve discarded the rent payment draft.");
        var activeDraft = command.Success ? null : previousDraft;
        var actionType = command.Success ? command.Groups["verb"].Value.ToLowerInvariant() switch
        {
            "record" or "add" or "log" or "enter" => WrenActionTypes.CreateRentPayment,
            "delete" or "remove" or "void" => WrenActionTypes.DeleteRentPayment,
            _ => WrenActionTypes.UpdateRentPayment
        } : activeDraft!.ActionType;

        static WrenPaymentTurn Reply(string message) => new(new WrenChatResponseDto
        {
            Content = message,
            ConversationTitle = "Rent payment"
        });

        if (command.Success && AdditionalPaymentCommand.IsMatch(command.Groups["body"].Value))
            return Reply("Please ask me to record, update, or delete one rent payment at a time.");

        if (_paymentService is null || !(await AuthorizeWrenActionAsync(actionType, organizationId, userId, cancellationToken)).IsAvailable)
            return Reply("You need rent payment management access in this workspace to make that change.");

        var requestedProperty = await FindNamedPropertyMentionAsync(organizationId, null, rawInput, cancellationToken);
        if (requestedProperty?.Properties.Count > 1)
            return Reply("I found more than one property with that name. Which property should I use for this payment?");
        var namedPropertyId = requestedProperty?.Properties is [var namedProperty] ? namedProperty.Id : (long?)null;
        if (namedPropertyId.HasValue && conversation.PropertyId.HasValue && namedPropertyId != conversation.PropertyId)
            return Reply("This chat is scoped to a different property. Say ‘switch to’ followed by the property name, then ask me to prepare the payment.");
        var conversationScopePropertyId = conversation.PropertyId ?? namedPropertyId ?? activeDraft?.PropertyId ?? contextPropertyId ??
            (await ReadPropertyFocusAsync(conversation, cancellationToken))?.PropertyId;

        var paymentMatches = PaymentIdReference.Matches(rawInput);
        if (paymentMatches.Count > 1) return Reply("Please provide one payment number at a time.");
        var paymentMatch = paymentMatches.FirstOrDefault();
        var paymentId = paymentMatch is { Success: true } && long.TryParse(paymentMatch.Groups["id"].Value, out var parsedPaymentId) ? parsedPaymentId : activeDraft?.PaymentId;
        var leaseMatches = LeaseIdReference.Matches(rawInput);
        if (leaseMatches.Count > 1) return Reply("Please provide one lease number at a time.");
        var leaseMatch = leaseMatches.FirstOrDefault();
        var leaseId = leaseMatch != null && long.TryParse(leaseMatch.Groups["id"].Value, out var parsedLeaseId) ? parsedLeaseId : activeDraft?.LeaseId;
        var amountMatches = PaymentAmount.Matches(rawInput);
        if (amountMatches.Count == 0) amountMatches = SpokenPaymentAmount.Matches(rawInput);
        if (amountMatches.Count == 0 && activeDraft?.Awaiting is "amount" or "fields")
            amountMatches = BarePaymentAmount.Matches(rawInput);
        if (amountMatches.Count > 1) return Reply("Please provide one payment amount at a time.");
        var amountMatch = amountMatches.FirstOrDefault();
        var amountText = amountMatch?.Groups["amount"].Value.TrimEnd('.') ?? string.Empty;
        var amount = amountMatch != null && ValidPaymentAmount.IsMatch(amountText) &&
            (amountMatch.Index == 0 || rawInput[amountMatch.Index - 1] != '-') && decimal.TryParse(amountText,
            NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedAmount) ? parsedAmount : activeDraft?.Amount;
        var dateMatch = PaymentDate.Match(rawInput);
        if (!dateMatch.Success && activeDraft?.Awaiting is "date" or "fields")
            dateMatch = BarePaymentDate.Match(rawInput);
        var paymentDate = dateMatch.Success && DateTime.TryParse(dateMatch.Groups["date"].Value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out var parsedDate) ? parsedDate.Date : activeDraft?.PaymentDate;
        var relativeDates = RelativePaymentDate.Matches(rawInput);
        var spokenDate = SpokenPaymentDate.Match(rawInput);
        if (relativeDates.Count == 1 && !dateMatch.Success && !spokenDate.Success)
        {
            var relativeDate = relativeDates[0];
            if (int.TryParse(relativeDate.Groups["days"].Value, out var daysAgo))
                paymentDate = localToday.Date.AddDays(-daysAgo);
            else if (Enum.TryParse<DayOfWeek>(relativeDate.Groups["weekday"].Value, true, out var weekday))
            {
                var elapsed = (7 + (int)localToday.DayOfWeek - (int)weekday) % 7;
                paymentDate = localToday.Date.AddDays(elapsed == 0 ? -7 : -elapsed);
            }
            else
                paymentDate = relativeDate.Groups["date"].Value.Equals("yesterday", StringComparison.OrdinalIgnoreCase)
                    ? localToday.Date.AddDays(-1) : localToday.Date;
        }
        else if (spokenDate.Success && !dateMatch.Success && relativeDates.Count == 0)
        {
            var year = spokenDate.Groups["year"].Success ? spokenDate.Groups["year"].Value : localToday.Year.ToString(CultureInfo.InvariantCulture);
            var text = $"{spokenDate.Groups["month"].Value} {spokenDate.Groups["day"].Value} {year}";
            if (DateTime.TryParseExact(text, "MMMM d yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var spokenPaymentDate))
                paymentDate = spokenPaymentDate.Date;
        }
        var dateUnclear = relativeDates.Count + (dateMatch.Success ? 1 : 0) + (spokenDate.Success ? 1 : 0) > 1 ||
            (PaymentDateToken.IsMatch(rawInput) || spokenDate.Success) && paymentDate is null;
        if (dateUnclear) paymentDate = null;
        var referenceMatch = PaymentReferenceInput.Match(rawInput);
        var reference = referenceMatch.Success ? referenceMatch.Groups["reference"].Value.Trim() : activeDraft?.Reference;

        WrenPaymentDraft Draft(string awaiting) => new(actionType, leaseId, paymentId, amount, paymentDate, reference,
            awaiting, DateTime.UtcNow.AddMinutes(30), activeDraft?.StartedByMessageId ?? userMessageId, conversationScopePropertyId);
        WrenPaymentTurn DraftReply(string message, string awaiting) => new(new WrenChatResponseDto
        {
            Content = message, ConversationTitle = "Rent payment"
        }, Draft: Draft(awaiting));

        if (rawInput.Contains('$') && amount is null && actionType != WrenActionTypes.CreateRentPayment)
            return DraftReply("Please provide the payment amount as a valid dollar amount.", "fields");

        if (actionType == WrenActionTypes.CreateRentPayment)
        {
            if (leaseId is null && contextLeaseId is > 0 && (conversationScopePropertyId == null || conversationScopePropertyId == contextPropertyId))
                leaseId = contextLeaseId;
            var scopedPropertyId = conversationScopePropertyId;
            if (leaseId is null && scopedPropertyId is > 0)
            {
                var scopedLeases = await ReadPaymentLeaseTargetsAsync(organizationId, scopedPropertyId.Value, cancellationToken);
                leaseId = ResolveLeaseReference(rawInput, scopedLeases, out var leaseChoices);
                if (leaseChoices.Count > 0)
                    return DraftReply($"Which lease should I use? {string.Join(" or ", leaseChoices)}.", "lease");
            }
            if (leaseId is null)
                return DraftReply("Which lease is this payment for? Tell me the lease number.", "lease");
            var lease = await _dataContext.Leases.AsNoTracking().Where(lease => lease.Id == leaseId && !lease.IsDeleted &&
                    lease.Unit.Property.OrganizationId == organizationId && !lease.Unit.Property.IsDeleted &&
                    (scopedPropertyId == null || lease.Unit.PropertyId == scopedPropertyId))
                .Select(lease => new { lease.Id, PropertyId = lease.Unit.PropertyId, PropertyName = lease.Unit.Property.Name, UnitName = lease.Unit.Name }).SingleOrDefaultAsync(cancellationToken);
            if (lease is null) return Reply("I couldn’t find that lease in this workspace.");
            WrenPaymentTurn CreateDraftReply(string message, string awaiting) => new(new WrenChatResponseDto
            {
                Content = message, ConversationTitle = "Rent payment"
            }, Draft: Draft(awaiting) with { PropertyId = lease.PropertyId }, RecordPaymentPreview: new WrenRecordPaymentPreviewDto(lease.Id, lease.PropertyId,
                amount, paymentDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), reference,
                lease.PropertyName, lease.UnitName, false));
            if (amount is null)
                return CreateDraftReply("What payment amount should I record for lease " + leaseId + "?", "amount");
            if (amount is not > 0)
                return CreateDraftReply("Please provide a payment amount greater than zero.", "amount");
            if (paymentDate is null)
                return CreateDraftReply(dateUnclear ? "Which date should I use for this payment? Please give me a single date." :
                    "What date should I record the payment for? You can say today, yesterday, or a date such as December 1.", "date");
            if (amount > 10_000_000m)
                return Reply("That payment amount is too large to record. Please check the amount and try again.");
            var payload = new PaymentMutationPayload("create", leaseId, null, amount, paymentDate,
                reference, null, null, null, null, null, null);
            var confirmation = NewPaymentConfirmation(organizationId, userId, conversation.Id, userMessageId, actionType, payload,
                "Record rent payment", $"Record {amount.Value:C2} for lease {lease.Id} on {paymentDate.Value:MMMM d, yyyy}? Confirm to add it.");
            return new WrenPaymentTurn(new WrenChatResponseDto
            {
                Content = $"I’m ready to record {amount.Value:C2} for lease {lease.Id} at {lease.PropertyName} {lease.UnitName} on {paymentDate.Value:MMMM d, yyyy}. Confirm to add it.", ConversationTitle = "Rent payment",
                PendingConfirmation = ToPendingConfirmation(confirmation, $"Record {amount.Value:C2} for lease {lease.Id} on {paymentDate.Value:MMMM d, yyyy}?"),
                Items = [new() { Title = $"Lease {lease.Id} · {lease.PropertyName}", Detail = lease.UnitName, Value = $"{amount.Value:C2} · {paymentDate.Value:MMM d, yyyy}" }]
            }, confirmation, [lease.PropertyName, lease.UnitName], RecordPaymentPreview: new WrenRecordPaymentPreviewDto(
                lease.Id, lease.PropertyId, amount, paymentDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                reference, lease.PropertyName, lease.UnitName, true));
        }

        var existingScopePropertyId = conversationScopePropertyId ?? (requestedProperty?.Properties is [var requested] ? requested.Id : null);
        if (paymentId is null && LatestPaymentReference.IsMatch(rawInput))
            paymentId = await FindLatestPaymentIdAsync(organizationId, existingScopePropertyId, cancellationToken);
        if (paymentId is null && DemonstrativePaymentReference.IsMatch(rawInput) && recentPaymentId is > 0)
            paymentId = recentPaymentId;
        if (paymentId is null)
            return DraftReply(actionType == WrenActionTypes.DeleteRentPayment
                ? "Which payment should I delete? Tell me the payment number."
                : "Which payment should I change? Tell me the payment number.", "payment");
        var payment = await _dataContext.Payments.AsNoTracking().Where(payment => payment.Id == paymentId && !payment.Lease.IsDeleted &&
                payment.Lease.Unit.Property.OrganizationId == organizationId && !payment.Lease.Unit.Property.IsDeleted &&
                (existingScopePropertyId == null || payment.Lease.Unit.PropertyId == existingScopePropertyId))
            .Select(payment => new { payment.Id, payment.LeaseId, payment.Amount, payment.PaymentDate, payment.Reference,
                payment.Method, payment.Status, payment.CreatedByUserId, payment.FeeId, payment.DepositId,
                payment.StripePaymentIntentId, payment.StripeChargeId, PropertyName = payment.Lease.Unit.Property.Name,
                PropertyLandlordId = payment.Lease.Unit.Property.LandlordId })
            .SingleOrDefaultAsync(cancellationToken);
        if (payment is null) return Reply("I couldn’t find that payment in this workspace.");
        if (payment.FeeId.HasValue || payment.DepositId.HasValue || !string.IsNullOrWhiteSpace(payment.StripePaymentIntentId) ||
            !string.IsNullOrWhiteSpace(payment.StripeChargeId))
            return Reply("That payment is managed by a fee, deposit, or online provider record and can’t be changed here.");
        if (actionType == WrenActionTypes.DeleteRentPayment && payment.CreatedByUserId != userId && payment.PropertyLandlordId != userId)
            return Reply("You can delete payments you recorded or payments for properties you own.");

        if (actionType == WrenActionTypes.UpdateRentPayment && dateUnclear)
            return DraftReply("Which date should I use for this payment? Please give me a single date.", "date");
        if (actionType == WrenActionTypes.UpdateRentPayment && amount is null && paymentDate is null && reference is null)
            return DraftReply("What should I change on payment " + payment.Id + "—the amount, date, or reference?", "fields");
        if (amount is <= 0 || amount > 10_000_000m)
            return Reply("Please provide a payment amount greater than zero.");

        var kind = actionType == WrenActionTypes.DeleteRentPayment ? "delete" : "update";
        var payloadForExisting = new PaymentMutationPayload(kind, payment.LeaseId, payment.Id, amount, paymentDate, reference,
            payment.Amount, payment.PaymentDate, payment.Reference, payment.Method, payment.Status, payment.CreatedByUserId);
        var prompt = kind == "delete"
            ? $"Delete payment {payment.Id} for {payment.Amount:C2} dated {payment.PaymentDate:MMMM d, yyyy}?"
            : $"Update payment {payment.Id}? Confirm to apply the requested change.";
        var label = kind == "delete" ? "Delete rent payment" : "Update rent payment";
        var existingConfirmation = NewPaymentConfirmation(organizationId, userId, conversation.Id, userMessageId, actionType,
            payloadForExisting, label, prompt);
        var changes = BuildPaymentChangeDetail(payment.Amount, payment.PaymentDate, amount, paymentDate, reference);
        return new WrenPaymentTurn(new WrenChatResponseDto
        {
            Content = kind == "delete"
                ? $"I’m ready to delete payment {payment.Id}, {payment.Amount:C2} dated {payment.PaymentDate:MMMM d, yyyy}. Confirm to delete it."
                : $"Update payment {payment.Id} at {payment.PropertyName}? {changes}.",
            ConversationTitle = "Rent payment", PendingConfirmation = ToPendingConfirmation(existingConfirmation, prompt),
            Items = [new() { Title = $"Payment {payment.Id} · {payment.PropertyName}",
                Detail = kind == "delete" ? $"{payment.Amount:C2} on {payment.PaymentDate:MMM d, yyyy}" : changes,
                Value = kind == "delete" ? "Delete" : "Update" }]
        }, existingConfirmation, [payment.PropertyName]);
    }

    private static WrenActionConfirmation NewPaymentConfirmation(long organizationId, long userId, long conversationId,
        long userMessageId, string actionType, PaymentMutationPayload payload, string label, string prompt) => new()
    {
        OrganizationId = organizationId, UserId = userId, ConversationId = conversationId, RequestedByMessageId = userMessageId,
        ActionType = actionType, FriendlyLabel = label, ActionPayloadJson = JsonSerializer.Serialize(payload, MaintenanceConfirmationJson),
        ExpiresAt = DateTime.UtcNow.AddMinutes(15)
    };

    private static WrenPendingConfirmationDto ToPendingConfirmation(WrenActionConfirmation confirmation, string prompt) => new()
    {
        ActionLabel = confirmation.FriendlyLabel, Status = "pending", ExpiresAt = confirmation.ExpiresAt, Prompt = prompt
    };

    private static string BuildPaymentChangeDetail(decimal currentAmount, DateTime currentPaymentDate,
        decimal? amount, DateTime? paymentDate, string? reference)
    {
        var changes = new List<string>();
        if (amount.HasValue) changes.Add($"Change the amount from {currentAmount:C2} to {amount.Value:C2}");
        if (paymentDate.HasValue) changes.Add($"Change the date from {currentPaymentDate:MMM d, yyyy} to {paymentDate.Value:MMM d, yyyy}");
        if (reference is not null) changes.Add("Update the payment reference");
        return string.Join(". ", changes);
    }

    private async Task<List<PaymentLeaseTarget>> ReadPaymentLeaseTargetsAsync(long organizationId, long propertyId,
        CancellationToken cancellationToken) =>
        await _dataContext.Leases.AsNoTracking().Where(lease => !lease.IsDeleted && lease.Unit.PropertyId == propertyId &&
                lease.Unit.Property.OrganizationId == organizationId && !lease.Unit.Property.IsDeleted)
            .OrderByDescending(lease => lease.Id)
            .Select(lease => new PaymentLeaseTarget(lease.Id, lease.Unit.PropertyId, lease.Unit.Property.Name,
                lease.Unit.Name, lease.Name, lease.IsActive))
            .ToListAsync(cancellationToken);

    private static long? ResolveLeaseReference(string rawInput, IReadOnlyList<PaymentLeaseTarget> leases,
        out List<string> choices)
    {
        choices = [];
        if (leases.Count == 1) return leases[0].Id;

        if (LatestLeaseReference.IsMatch(rawInput)) return leases.FirstOrDefault()?.Id;

        if (ActiveLeaseReference.IsMatch(rawInput))
        {
            var active = leases.Where(lease => lease.IsActive).ToList();
            if (active.Count == 1) return active[0].Id;
            if (active.Count > 1) choices = active.Select(LeaseChoice).ToList();
            return null;
        }

        var named = leases.Where(lease => ContainsLeaseLabel(rawInput, lease.UnitName) ||
            ContainsLeaseLabel(rawInput, lease.LeaseName)).ToList();
        if (named.Count == 1) return named[0].Id;
        if (named.Count > 1) choices = named.Select(LeaseChoice).ToList();
        return null;
    }

    private static bool ContainsLeaseLabel(string input, string? unitName)
    {
        if (string.IsNullOrWhiteSpace(unitName) || unitName.Trim().Length < 2) return false;
        var words = unitName.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var phrase = string.Join(@"\s+", words.Select(Regex.Escape));
        return Regex.IsMatch(input, $@"(?<![\p{{L}}\p{{Nd}}]){phrase}(?![\p{{L}}\p{{Nd}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string LeaseChoice(PaymentLeaseTarget lease) =>
        $"lease {lease.Id} for {lease.LeaseName ?? lease.UnitName}";

    private async Task<long?> FindLatestPaymentIdAsync(long organizationId, long? propertyId,
        CancellationToken cancellationToken) =>
        await _dataContext.Payments.AsNoTracking().Where(payment => !payment.Lease.IsDeleted &&
                payment.Lease.Unit.Property.OrganizationId == organizationId && !payment.Lease.Unit.Property.IsDeleted &&
                (propertyId == null || payment.Lease.Unit.PropertyId == propertyId))
            .OrderByDescending(payment => payment.PaymentDate).ThenByDescending(payment => payment.Id)
            .Select(payment => (long?)payment.Id).FirstOrDefaultAsync(cancellationToken);

    private static PaymentMutationPayload? ReadPaymentMutationPayload(WrenActionConfirmation confirmation)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<PaymentMutationPayload>(confirmation.ActionPayloadJson, MaintenanceConfirmationJson);
            return payload switch
            {
                { Kind: "create", LeaseId: > 0, PaymentId: null, Amount: > 0 and <= 10_000_000m, PaymentDate: not null } when confirmation.ActionType == WrenActionTypes.CreateRentPayment => payload,
                { Kind: "update", LeaseId: > 0, PaymentId: > 0, ExpectedAmount: not null, ExpectedPaymentDate: not null } when confirmation.ActionType == WrenActionTypes.UpdateRentPayment &&
                    (payload.Amount.HasValue || payload.PaymentDate.HasValue || payload.Reference is not null) => payload,
                { Kind: "delete", LeaseId: > 0, PaymentId: > 0, ExpectedAmount: not null, ExpectedPaymentDate: not null } when confirmation.ActionType == WrenActionTypes.DeleteRentPayment => payload,
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    private async Task<MaintenanceApiResult<PaymentMutationResult>> ExecutePaymentMutationAsync(WrenActionConfirmation snapshot,
        CancellationToken cancellationToken)
    {
        var current = await ClaimMaintenanceConfirmationAsync(snapshot, cancellationToken);
        var payload = ReadPaymentMutationPayload(current);
        if (payload is null || _paymentService is null)
            throw new MaintenanceConfirmationRejection("failed", "invalid_payload", "This payment draft could not be used. Ask Wren to prepare it again.");
        var conversationScope = await _dataContext.WrenConversations.AsNoTracking().Where(conversation =>
                conversation.Id == current.ConversationId && conversation.OrganizationId == current.OrganizationId &&
                conversation.UserId == current.UserId && !conversation.IsArchived)
            .Select(conversation => new { conversation.PropertyId }).SingleOrDefaultAsync(cancellationToken);
        if (conversationScope is null) throw PaymentScopeChanged();
        var conversationPropertyId = conversationScope.PropertyId;

        if (payload.Kind == "create")
        {
            var leaseExists = await _dataContext.Leases.AsNoTracking().AnyAsync(lease => lease.Id == payload.LeaseId && !lease.IsDeleted &&
                lease.Unit.Property.OrganizationId == current.OrganizationId && !lease.Unit.Property.IsDeleted &&
                (conversationPropertyId == null || lease.Unit.PropertyId == conversationPropertyId), cancellationToken);
            if (!leaseExists) throw PaymentScopeChanged();
            var created = await _paymentService.AddManualPayment(new AddPaymentDto
            {
                LeaseId = payload.LeaseId!.Value, Amount = payload.Amount!.Value, PaymentDate = payload.PaymentDate!.Value,
                Reference = payload.Reference ?? string.Empty, CreatedByUserId = current.UserId, Method = "Manual Entry", Status = "Completed"
            }, current.OrganizationId);
            if (!created.Success) throw new MaintenanceConfirmationRejection("failed", "payment_create_failed", "The rent payment could not be recorded. Review the lease and try again.");
            var added = created.Data?.OrderByDescending(payment => payment.Id).FirstOrDefault(payment => payment.LeaseId == payload.LeaseId &&
                payment.CreatedByUserId == current.UserId && payment.Amount == payload.Amount && payment.PaymentDate.Date == payload.PaymentDate.Value.Date);
            if (added is null) throw new InvalidOperationException("The recorded payment could not be identified.");
            FinalizeMaintenanceConfirmation(current, "completed", "completed", "Rent payment recorded.");
            return MaintenanceApiResult<PaymentMutationResult>.Success(new(added.Id, added.LeaseId));
        }

        if (_dataContext.Database.IsSqlServer())
        {
            await _dataContext.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT payment.Id FROM [financial].[Payments] AS payment WITH (UPDLOCK, HOLDLOCK)
                INNER JOIN [lease].[Leases] AS lease ON lease.Id = payment.LeaseId
                INNER JOIN [property].[Units] AS unit ON unit.Id = lease.UnitId
                INNER JOIN [property].[Properties] AS property ON property.Id = unit.PropertyId
                WHERE payment.Id = {payload.PaymentId} AND payment.LeaseId = {payload.LeaseId}
                    AND property.OrganizationId = {current.OrganizationId} AND property.IsDeleted = 0 AND lease.IsDeleted = 0;
                """, cancellationToken);
        }
        var target = await _dataContext.Payments.AsNoTracking().Where(payment => payment.Id == payload.PaymentId && !payment.Lease.IsDeleted &&
                payment.LeaseId == payload.LeaseId && payment.Lease.Unit.Property.OrganizationId == current.OrganizationId && !payment.Lease.Unit.Property.IsDeleted &&
                (conversationPropertyId == null || payment.Lease.Unit.PropertyId == conversationPropertyId))
            .Select(payment => new { payment.Id, payment.Amount, payment.PaymentDate, payment.Reference, payment.Method, payment.Status,
                payment.CreatedByUserId, payment.FeeId, payment.DepositId, payment.StripePaymentIntentId, payment.StripeChargeId })
            .SingleOrDefaultAsync(cancellationToken);
        if (target is null || target.FeeId.HasValue || target.DepositId.HasValue || !string.IsNullOrWhiteSpace(target.StripePaymentIntentId) ||
            !string.IsNullOrWhiteSpace(target.StripeChargeId)) throw PaymentScopeChanged();
        if (target.Amount != payload.ExpectedAmount || target.PaymentDate != payload.ExpectedPaymentDate ||
            !string.Equals(target.Reference, payload.ExpectedReference, StringComparison.Ordinal) ||
            !string.Equals(target.Method, payload.ExpectedMethod, StringComparison.Ordinal) ||
            !string.Equals(target.Status, payload.ExpectedStatus, StringComparison.Ordinal) || target.CreatedByUserId != payload.ExpectedCreatedByUserId)
            throw PaymentChanged();

        if (payload.Kind == "update")
        {
            var updated = await _paymentService.UpdatePayment(target.Id, new UpdatePaymentDto
            {
                Amount = payload.Amount, PaymentDate = payload.PaymentDate, Reference = payload.Reference
            }, current.OrganizationId);
            if (!updated.Success) throw new MaintenanceConfirmationRejection("failed", "payment_update_failed", "The rent payment could not be updated. Review it and ask Wren to prepare the change again.");
            FinalizeMaintenanceConfirmation(current, "completed", "completed", "Rent payment updated.");
            return MaintenanceApiResult<PaymentMutationResult>.Success(new(target.Id, payload.LeaseId));
        }

        var deleted = await _paymentService.DeletePayment(target.Id, current.UserId);
        if (!deleted.Success) throw new MaintenanceConfirmationRejection("failed", "payment_delete_failed", "The rent payment could not be deleted. Review it and ask Wren to prepare the change again.");
        FinalizeMaintenanceConfirmation(current, "completed", "completed", "Rent payment deleted.");
        return MaintenanceApiResult<PaymentMutationResult>.Success(new(target.Id, payload.LeaseId));
    }

    private static MaintenanceConfirmationRejection PaymentScopeChanged() => new("failed", "invalid_scope",
        "This payment is no longer available in this workspace. Review the current payment and ask Wren to prepare the change again.");
    private static MaintenanceConfirmationRejection PaymentChanged() => new("failed", "version_conflict",
        "This payment changed after the draft was prepared. Review the current payment and ask Wren to prepare the change again.");
}
