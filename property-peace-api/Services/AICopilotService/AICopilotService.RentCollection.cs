using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;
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
    private static readonly Regex LocalRentReference = new(
        @"\b(?:here|(?:this|the current|the selected)\s+(?:property|building))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private sealed record OverdueRentReceipt(long? PropertyId, bool HasOverdue);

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

        var scope = await ResolveOverdueRentPropertyAsync(organizationId, propertyId, contextPropertyId, question, recentPropertyId,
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
        var (answer, displayValues) = includeContacts
            ? BuildOverdueTenantResponse(overdue)
            : BuildOverdueRentResponse(overdue, includeTenantNames);
        return await PersistAssistantResponseAsync(operation, conversation, userMessage, answer, isFirstTurn,
            cancellationToken, sensitiveValues, [BuildSource(RentCollectionSourceKind, DateTime.UtcNow)], displayValues,
            serverReceiptKind: includeContacts ? null : OverdueRentReceiptKind,
            serverRentPropertyId: includeContacts ? null : scope.PropertyId);
    }

    private async Task<(long? PropertyId, string? Message)> ResolveOverdueRentPropertyAsync(long organizationId,
        long? propertyId, long? contextPropertyId, string? question, long? recentPropertyId, CancellationToken cancellationToken)
    {
        if (question == null)
        {
            if (propertyId.HasValue || !recentPropertyId.HasValue) return (propertyId, null);
            return await IsRentPropertyAvailableAsync(organizationId, recentPropertyId.Value, cancellationToken)
                ? (recentPropertyId, null) : (null, "That property is no longer available in this workspace.");
        }

        var reference = OverdueRentProperty.Match(question).Groups["property"];
        if (!reference.Success) reference = LeadingOverdueRentProperty.Match(question).Groups["property"];
        if (LocalRentReference.IsMatch(question) && (!reference.Success || LocalRentReference.IsMatch(reference.Value)))
        {
            if (propertyId.HasValue) return (propertyId, null);
            if (contextPropertyId is > 0 && await IsRentPropertyAvailableAsync(organizationId, contextPropertyId.Value, cancellationToken))
                return (contextPropertyId, null);
            return (null, "Which property should I check? Open it or tell me its name.");
        }

        if (!reference.Success || NormalizeForMatch(reference.Value) is "anyone" or "anybody" or "someone" or "anytenant" or
            "anytenants" or "mytenant" or "mytenants" or "ourtenant" or "ourtenants" or "me" or "us" or
            "myportfolio" or "ourportfolio" or "theportfolio" or "thisworkspace" or "theworkspace" or "allproperties" or
            "allmyproperties" or "allourproperties" or "themonth" or "thismonth")
            return (propertyId, null);
        var matches = FindStatusProperties(reference.Value, await _propertyRepository.GetPropertiesByOrganizationId(organizationId), organizationId);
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

    private static OverdueRentReceipt? ReadOverdueRentReceipt(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || !json.Contains(OverdueRentReceiptKind, StringComparison.Ordinal)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var receipt = document.RootElement;
            if (receipt.ValueKind != JsonValueKind.Object || !receipt.TryGetProperty("_serverReceiptKind", out var kind) ||
                kind.ValueKind != JsonValueKind.String || kind.GetString() != OverdueRentReceiptKind)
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
