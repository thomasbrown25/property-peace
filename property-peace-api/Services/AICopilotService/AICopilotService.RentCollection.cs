using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Dtos.Property;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.Payments;
using brownstone_hub_api.Services.WrenActions;
using brownstone_hub_api.Utils;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string RentArrears = @"(?:overdue|past[- ]due|late|unpaid|delinquent|in\s+arrears)";
    private const string RentPayments = @"(?:rent(?:\s+payments?)?|payments?)";
    private static readonly Regex OverdueRentProperty = new(
        $@"\b(?:{RentArrears}\s+{RentPayments}|{RentPayments}\s+(?:(?:is|are|still|currently)\s+)*{RentArrears}|(?:behind|late|overdue)\s+(?:on|with)\s+(?:(?:their|the|my|our)\s+)?rent)(?:\s+(?:right now|currently|today))?\s+(?:at|for|in|on)\s+(?<property>.+?)(?:,?\s+(?:right now|currently|today|please))?[.!?]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex LeadingOverdueRentProperty = new(
        $@"\bdoes\s+(?<property>[^.!?]+?)\s+have\s+(?:any\s+)?{RentArrears}\s+{RentPayments}\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex OverdueRentLocationFollowUp = new(
        @"^\s*(?:and|(?:and\s+)?(?:what|how)\s+about)\s+(?:at|for|in|on)\s+(?<property>.+?)\s*[?.!]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private sealed record OverdueRentReceipt(long? PropertyId, bool HasOverdue);

    private static WrenChatResponseDto BuildLatestRentPaymentResponse(IEnumerable<LoadPaymentDto> payments, bool propertyScoped)
    {
        // Use the same payment timestamp and completed statuses shown in the payment ledger.
        var latest = payments.Where(payment => payment.FeeId == null && payment.DepositId == null &&
                payment.Status?.Trim().ToLowerInvariant() is "completed" or "succeeded" or "paid")
            .OrderByDescending(payment => payment.PaymentDate).ThenByDescending(payment => payment.Id).FirstOrDefault();
        var scope = propertyScoped ? " for this property" : "";
        if (latest == null)
            return new() { Content = $"I didn’t find any completed rent payments{scope}.", ConversationTitle = "Latest rent payment" };

        var date = latest.PaymentDate.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        var amount = latest.Amount.ToString("C", CultureInfo.GetCultureInfo("en-US"));
        return new()
        {
            Content = $"The latest completed rent payment{scope} was {amount} on {date}.",
            ResolvedPaymentId = latest.Id,
            ConversationTitle = "Latest rent payment",
            ActivityLabel = "Latest rent payment",
            Metrics =
            [
                new() { Label = "Payment date", Value = date },
                new() { Label = "Amount", Value = latest.Amount.ToString("0.00", CultureInfo.InvariantCulture), Money = true }
            ]
        };
    }

    private async Task<ServiceResponse<WrenChatResponseDto>> AnswerOverdueRentAsync(
        WrenChatOperation operation, WrenConversation conversation, WrenMessage userMessage, long organizationId, long userId,
        long? propertyId, long? contextPropertyId, string? question, long? recentPropertyId, bool includeContacts,
        bool includeTenantNames, bool isFirstTurn, IReadOnlyList<string?> sensitiveValues, CancellationToken cancellationToken)
    {
        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadRentPayments, organizationId, userId, cancellationToken)).IsAvailable ||
            includeContacts && !(await AuthorizeWrenActionAsync(WrenActionTypes.ReadTenantContacts, organizationId, userId,
                cancellationToken)).IsAvailable)
            return await TerminalizeChatErrorAsync(operation,
                ServiceResponse<WrenChatResponseDto>.CreateError(WrenActionErrorCodes.Forbidden, statusCode: StatusCodes.Status403Forbidden),
                "rejected", "forbidden", cancellationToken);

        var scope = await ResolveOverdueRentPropertyAsync(conversation, propertyId, contextPropertyId, question, recentPropertyId,
            cancellationToken);
        if (scope.Message != null)
            return await PersistAssistantResponseAsync(operation, conversation, userMessage, new() { Content = scope.Message },
                isFirstTurn, cancellationToken, sensitiveValues);

        // Use the same current-period records as the landlord Leases overdue view.
        var rentCollection = await _rentCollectionService.GetRentCollection(organizationId, scope.PropertyId, includeLifetime: true);
        cancellationToken.ThrowIfCancellationRequested();
        if (rentCollection is not { Success: true, Data.RentRecords: { } records })
            return await PersistAssistantResponseAsync(operation, conversation, userMessage,
                new() { Content = "I couldn’t check Rent Collection right now. Try again in a moment." },
                isFirstTurn, cancellationToken, sensitiveValues);

        var overdue = records.Where(record => record.RentDueIsOverdue &&
            (!scope.PropertyId.HasValue || record.PropertyId == scope.PropertyId.Value)).ToList();
        string? propertyLabel = null;
        if (!includeContacts && scope.PropertyId is { } scopedPropertyId)
        {
            var property = await ReadablePropertyViews(organizationId, scopedPropertyId).SingleOrDefaultAsync(cancellationToken);
            propertyLabel = OverdueRentPropertyLabel(property) ?? "This property";
        }
        var (answer, displayValues) = includeContacts
            ? BuildOverdueTenantResponse(overdue)
            : BuildOverdueRentResponse(overdue, includeTenantNames, propertyLabel);
        if (includeContacts && scope.PropertyId == null)
            answer.Content = $"I checked across all your properties. {answer.Content}";
        var focus = !conversation.PropertyId.HasValue && (scope.PropertyId.HasValue || question != null)
            ? new PropertyFocus(scope.PropertyId) : null;
        return await PersistAssistantResponseAsync(operation, conversation, userMessage, answer, isFirstTurn,
            cancellationToken, sensitiveValues, [BuildSource(RentCollectionSourceKind, DateTime.UtcNow)], displayValues,
            serverReceiptKind: includeContacts ? null : OverdueRentReceiptKind,
            serverRentPropertyId: includeContacts ? null : scope.PropertyId,
            propertyFocus: focus);
    }

    private async Task<ServiceResponse<WrenChatResponseDto>> AnswerRentCollectionStatusAsync(
        WrenChatOperation operation, WrenConversation conversation, WrenMessage userMessage, long organizationId, long userId,
        long? propertyId, bool isFirstTurn, IReadOnlyList<string?> sensitiveValues,
        CancellationToken cancellationToken)
    {
        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadRentPayments, organizationId, userId, cancellationToken)).IsAvailable)
            return await TerminalizeChatErrorAsync(operation,
                ServiceResponse<WrenChatResponseDto>.CreateError(WrenActionErrorCodes.Forbidden, statusCode: StatusCodes.Status403Forbidden),
                "rejected", "forbidden", cancellationToken);

        if (propertyId is not { } collectionPropertyId)
        {
            var collection = await _rentCollectionService.GetRentCollection(organizationId, includeLifetime: true);
            if (collection is not { Success: true, Data.Summary: { } summary })
                return await PersistAssistantResponseAsync(operation, conversation, userMessage,
                    new() { Content = "I couldn’t check portfolio rent collection right now." }, isFirstTurn, cancellationToken, sensitiveValues);

            return await PersistAssistantResponseAsync(operation, conversation, userMessage, new()
            {
                ConversationTitle = "Rent collection",
                Content = $"Across your portfolio, {FormatMoney(summary.CollectedThisMonth)} has been collected toward " +
                    $"{FormatMoney(summary.ExpectedThisMonth)} scheduled this month. {FormatMoney(summary.Overdue)} is overdue."
            }, isFirstTurn, cancellationToken, sensitiveValues, [BuildSource(RentCollectionSourceKind, DateTime.UtcNow)],
                propertyFocus: new PropertyFocus(null));
        }

        // The lease ledger allocates finalized payments to their oldest rent charges. Never infer a
        // current balance by subtracting receipt dates from monthly rent; a receipt may settle an
        // older installment. This is also the ledger behind the property charge details.
        var timezone = (await _userRepository.GetUserSettings(userId))?.Timezone;
        var localToday = string.IsNullOrWhiteSpace(timezone) ? DateTime.Today : TimezoneHelper.GetLocalToday(timezone);
        var currentMonth = new DateTime(localToday.Year, localToday.Month, 1);
        var leaseIds = await _dataContext.Leases.AsNoTracking()
            .Where(lease => lease.OrganizationId == organizationId && lease.Unit.PropertyId == collectionPropertyId && lease.IsActive &&
                !lease.IsDeleted && !lease.Unit.Property.IsDeleted)
            .Select(lease => lease.Id).ToListAsync(cancellationToken);
        var ledger = new LeaseChargeLedger(_dataContext);
        var rentCharges = new List<LeaseChargeDto>();
        foreach (var leaseId in leaseIds)
            rentCharges.AddRange((await ledger.ForLandlord(leaseId, organizationId, localToday) ?? [])
                .Where(charge => charge.Type == "Rent"));

        var currentCharges = rentCharges.Where(charge => charge.DueDate >= currentMonth && charge.DueDate < currentMonth.AddMonths(1)).ToList();
        if (currentCharges.Count == 0)
            return await PersistAssistantResponseAsync(operation, conversation, userMessage,
                new() { Content = $"I don’t see a scheduled rent charge for {currentMonth:MMMM} in the lease ledger for this property." },
                isFirstTurn, cancellationToken, sensitiveValues);

        var currentDue = currentCharges.Sum(charge => Math.Max(0m, charge.Remaining));
        var overdue = rentCharges.Where(charge => charge.DueDate < currentMonth).Sum(charge => Math.Max(0m, charge.Remaining));
        var appliedFromThisMonth = currentCharges.SelectMany(charge => charge.Payments)
            .Where(payment => payment.PaymentDate >= currentMonth && payment.PaymentDate < currentMonth.AddMonths(1))
            .Sum(payment => payment.Amount);
        var appliedToCurrentMonth = currentCharges.Sum(charge => charge.Paid);
        var priorCredit = currentCharges.SelectMany(charge => charge.Payments)
            .Where(payment => payment.PaymentDate < currentMonth).Sum(payment => payment.Amount);
        var content = currentDue == 0m
            ? $"{currentMonth:MMMM} rent was paid in full: {FormatMoney(appliedToCurrentMonth)} applied." +
                (priorCredit > 0m ? $" {FormatMoney(priorCredit)} was credited before {currentMonth:MMMM}, and {FormatMoney(appliedFromThisMonth)} came from {currentMonth:MMMM} payments." : string.Empty) +
                (overdue == 0m ? " No rent is currently due or overdue." : $" {FormatMoney(overdue)} from an earlier period is still overdue.")
            : $"{currentMonth:MMMM} rent has {FormatMoney(currentDue)} remaining, and {FormatMoney(overdue)} from earlier periods is overdue.";
        var response = new WrenChatResponseDto
        {
            Content = content,
            ConversationTitle = "Rent collection",
            ActivityLabel = "Rent collection status",
            ActivityStatus = currentDue == 0m && overdue == 0m ? "No rent currently due" : "Rent balance needs attention",
            Metrics =
            [
                new() { Label = "Current rent due", Value = currentDue.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                new() { Label = "Overdue rent", Value = overdue.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                new() { Label = $"Applied to {currentMonth:MMMM}", Value = appliedToCurrentMonth.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                new() { Label = $"From {currentMonth:MMMM} payments", Value = appliedFromThisMonth.ToString("0.00", CultureInfo.InvariantCulture), Money = true }
            ]
        };
        var propertyFocus = !conversation.PropertyId.HasValue ? new PropertyFocus(collectionPropertyId) : null;
        var scopeLabel = await LabelPropertyReportAsync(response, organizationId, collectionPropertyId, cancellationToken);
        return await PersistAssistantResponseAsync(operation, conversation, userMessage, response, isFirstTurn,
            cancellationToken, sensitiveValues,
            [new() { Kind = "lease-rent-ledger", Label = "Lease ledger", WorkflowRoute = "/landlord/leases", RetrievedAtUtc = DateTime.UtcNow }],
            exactAllowedDisplayValues: [scopeLabel],
            propertyFocus: propertyFocus);
    }

    private async Task<(long? PropertyId, string? Message)> ResolveOverdueRentPropertyAsync(WrenConversation conversation,
        long? propertyId, long? contextPropertyId, string? question, long? recentPropertyId, CancellationToken cancellationToken)
    {
        var organizationId = conversation.OrganizationId;
        if (question == null)
        {
            if (propertyId.HasValue || !recentPropertyId.HasValue) return (propertyId, null);
            return await IsRentPropertyAvailableAsync(organizationId, recentPropertyId.Value, cancellationToken)
                ? (recentPropertyId, null) : (null, "That property is no longer available in this workspace.");
        }

        var reference = OverdueRentProperty.Match(question).Groups["property"];
        if (!reference.Success) reference = LeadingOverdueRentProperty.Match(question).Groups["property"];
        var locationFollowUp = OverdueRentLocationFollowUp.Match(question);
        if (!reference.Success && locationFollowUp.Success) reference = locationFollowUp.Groups["property"];
        if (IsRelativeReportProperty(question) && (!reference.Success || IsRelativeReportProperty(reference.Value) ||
            NormalizeForMatch(reference.Value) is "there" or "it" or "thatone" or "thisone"))
        {
            if (propertyId.HasValue) return (propertyId, null);
            var contextual = await ResolvePropertyReadFocusAsync(conversation, contextPropertyId, false, cancellationToken);
            if (contextual.Focus?.PropertyId is { } currentId) return (currentId, null);
            if (contextual.Error != null) return (null, contextual.Error);
            return (null, "Which property should I check? Open it or tell me its name.");
        }

        if (!reference.Success || NormalizeForMatch(reference.Value) is "anyone" or "anybody" or "someone" or "anytenant" or
            "anytenants" or "mytenant" or "mytenants" or "ourtenant" or "ourtenants" or "me" or "us" or
            "myportfolio" or "ourportfolio" or "theportfolio" or "thisworkspace" or "theworkspace" or "allproperties" or
            "allmyproperties" or "allourproperties" or "themonth" or "thismonth")
        {
            var contextual = await ResolvePropertyReportAsync(conversation, contextPropertyId, question, cancellationToken);
            return (contextual.Focus?.PropertyId, contextual.Error);
        }
        var properties = locationFollowUp.Success
            ? await ReadablePropertyViews(organizationId, null).ToListAsync(cancellationToken)
            : await _propertyRepository.GetPropertiesByOrganizationId(organizationId);
        var matches = FindStatusProperties(reference.Value, properties, organizationId);
        return matches.Count switch
        {
            0 => (null, "I couldn’t match that property in this workspace. Tell me its name or open the property you mean."),
            > 1 => (null, "I found more than one property with that name. Tell me the street address or open the property you mean."),
            _ when propertyId.HasValue && propertyId.Value != matches[0].Id =>
                (null, "This chat is scoped to a different property. Open a chat for the property you want me to check."),
            _ => (matches[0].Id, null)
        };
    }

    private Task<bool> IsRentPropertyAvailableAsync(long organizationId, long propertyId, CancellationToken cancellationToken) =>
        _dataContext.Properties.AsNoTracking().AnyAsync(property => property.Id == propertyId && property.OrganizationId == organizationId &&
            !property.IsDeleted, cancellationToken);

    private static string? OverdueRentPropertyLabel(LoadPropertyDto? property) =>
        SafeMaintenanceLabel(property?.Name, allowAddress: true) ?? SafeMaintenanceLabel(property?.StreetAddress, allowAddress: true);

    private static OverdueRentReceipt? ReadOverdueRentReceipt(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || !json.Contains("overdue-rent-status-v", StringComparison.Ordinal)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var receipt = document.RootElement;
            if (receipt.ValueKind != JsonValueKind.Object || !receipt.TryGetProperty("_serverReceiptKind", out var kind) ||
                kind.ValueKind != JsonValueKind.String || kind.GetString() is not (OverdueRentReceiptKind or LegacyOverdueRentReceiptKind))
                return null;
            var response = receipt.Deserialize<WrenChatResponseDto>();
            if (response == null || response.ActivityLabel != "Rent status" ||
                !response.Sources.Any(source => source.Kind is RentCollectionSourceKind or "rent-payments")) return null;

            long? propertyId = receipt.TryGetProperty("_rentPropertyId", out var property) && property.ValueKind == JsonValueKind.Number &&
                property.TryGetInt64(out var id) && id > 0 ? id : null;
            return new(propertyId, Regex.IsMatch(response.ActivityStatus ?? string.Empty, @"^[1-9]\d* overdue (?:lease|leases)$",
                RegexOptions.CultureInvariant));
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
