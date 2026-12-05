using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Models;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string PropertyFocusReceiptKey = "_propertyFocus";
    private const string PropertyContextSwitchReceipt = "{\"_propertyContextSwitched\":true}";
    private const string PropertyPageRoutePrefix = "/landlord/property/";

    // This is the subject of the conversation. Its pinned PropertyId remains the access boundary.
    // A receipt containing null records an explicit switch back to the portfolio.
    private sealed record PropertyFocus(long? PropertyId);
    private sealed record PropertyScopeSwitch(long? PropertyId, string ScopeLabel);

    private static string PropertyContextQuestion(WrenPropertyContextChoiceDto choice) =>
        $"Do you mean {choice.ChatPropertyName} from this chat, or {choice.PagePropertyName}, the property you have open?";

    private static readonly Regex PortfolioWideRead = new(
        @"\b(?:all\s+(?:(?:my|our|the)\s+)?properties|(?:across|throughout)\s+(?:(?:my|our|the)\s+)?portfolio|(?:whole|entire)\s+(?:portfolio|workspace|organization)|portfolio[-\s]wide)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex RelativePropertyReference = new(
        @"\b(?:(?:this|that|current|selected|open)\s+(?:property|house|building|rental)|rename\s+this\s+to)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex RelativeReportLocation = new(@"\b(?:here|(?:at|in|for|from)\s+(?:there|it|this\s+one|that\s+one))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private const string ScopeCommandPrefix = @"^\s*(?:(?:can|could|would|will)\s+you\s+)?(?:please\s+)?";
    private const string PortfolioScopeTarget = @"(?:all\s+(?:(?:my|our|the)\s+)?properties|(?:(?:my|our|the)\s+)?(?:(?:whole|entire|full)\s+)?portfolio(?:\s+scope)?|portfolio[-\s]wide(?:\s+scope)?)";
    private static readonly Regex ExplicitPropertyScopeSwitch = new(
        ScopeCommandPrefix + @"(?:(?:switch|change)\s+(?:(?:(?:my|our|this|the)\s+)?(?:chat(?:['’]s)?\s+scope|property\s+scope|chat|property|properties|scope|me|us)\s+)?(?:back\s+)?to\s+|(?:use|select)\s+(?:the\s+)?(?:property|scope)\s+)(?<target>.+?)\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ResetPropertyScope = new(
        ScopeCommandPrefix + $@"(?:(?:reset|clear|unpin)\s+(?:(?:my|our|this|the)\s+)?(?:(?:chat(?:['’]s)?|property)\s+)?scope|(?:go\s+back\s+to|return\s+to)\s+{PortfolioScopeTarget})\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PortfolioScopeSelection = new(
        $@"^{PortfolioScopeTarget}(?:\s+(?:only|again|now|please))*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PropertyScopeId = new(@"^property\s+#?(?<id>[1-9][0-9]*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static bool AsksAboutPortfolio(string input) => PortfolioWideRead.IsMatch(input) || IsPropertyListRequest(input);

    private static bool IsRelativeReportProperty(string input) =>
        RelativePropertyReference.IsMatch(input) || RelativeReportLocation.IsMatch(input);

    // Switching a chat's durable scope is intentionally opt-in. A named property in a report
    // selects that report only, while this command updates later workflow turns as well.
    private async Task<(PropertyScopeSwitch? Switch, string? Error)> TryReadExplicitPropertyScopeSwitchAsync(
        WrenConversation conversation, string input, CancellationToken cancellationToken)
    {
        if (ResetPropertyScope.IsMatch(input)) return (new PropertyScopeSwitch(null, "All properties"), null);
        var command = ExplicitPropertyScopeSwitch.Match(input);
        if (!command.Success) return (null, null);

        var target = command.Groups["target"].Value.Trim();
        if (target.EndsWith(" only", StringComparison.OrdinalIgnoreCase)) target = target[..^5].TrimEnd();
        if (PortfolioScopeSelection.IsMatch(target))
            return (new PropertyScopeSwitch(null, "All properties"), null);

        var explicitId = PropertyScopeId.Match(target);
        if (!long.TryParse(explicitId.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var propertyId))
        {
            var mention = await FindNamedPropertyMentionAsync(conversation.OrganizationId, null, target, cancellationToken);
            if (mention is { Properties.Count: > 1 })
                return (null, "I found more than one matching property. Which property should I switch to? You can use its street address.");
            if (mention?.Properties is not [var property])
                return (null, "I couldn't find that property in this workspace. Tell me the property name or street address to switch the chat.");
            propertyId = property.Id;
        }

        var readable = await ReadablePropertyViews(conversation.OrganizationId, propertyId)
            .SingleOrDefaultAsync(cancellationToken);
        if (readable == null)
            return (null, "That property is no longer available in this workspace. Which property should I switch to?");

        var label = OverdueRentPropertyLabel(readable) ?? "the selected property";
        return (new PropertyScopeSwitch(propertyId, label), null);
    }

    // A name or an explicit reference may scope a report for this turn. Only the selector's
    // pinned property can scope a general report. Page navigation and past answers are context.
    private async Task<(PropertyFocus? Focus, string? Error)> ResolvePropertyReportAsync(WrenConversation conversation,
        long? pagePropertyId, string input, CancellationToken cancellationToken)
    {
        if (PortfolioWideRead.IsMatch(input))
            return conversation.PropertyId.HasValue
                ? (null, "Choose All properties in the scope selector to check the full portfolio.")
                : (new PropertyFocus(null), null);

        var mention = await FindNamedPropertyMentionAsync(conversation.OrganizationId, null, input, cancellationToken);
        if (mention is { Properties.Count: > 1 })
            return (null, "I found more than one matching property. Which property should I check? You can use its street address.");
        if (mention?.Properties is [var property])
            return conversation.PropertyId is { } pinned && pinned != property.Id
                ? (null, "This chat is scoped to a different property. Select the property you want me to check.")
                : (new PropertyFocus(property.Id), null);

        if (!IsRelativeReportProperty(input)) return (new PropertyFocus(conversation.PropertyId), null);

        var relative = await ResolvePropertyReadFocusAsync(conversation, pagePropertyId, false, cancellationToken);
        return relative.Focus?.PropertyId != null || relative.Error != null
            ? relative : (null, "Which property should I check? Open it or tell me its name.");
    }

    private async Task<string?> LabelPropertyReportAsync(WrenChatResponseDto response, long organizationId,
        long? propertyId, CancellationToken cancellationToken)
    {
        if (!propertyId.HasValue) return null;
        var property = await ReadablePropertyViews(organizationId, propertyId).SingleOrDefaultAsync(cancellationToken);
        var label = OverdueRentPropertyLabel(property) ?? "the selected property";
        response.Content = $"For {label}.\n\n{response.Content}";
        return label;
    }

    private async Task<long?> ReadRequestPagePropertyAsync(long organizationId, WrenChatRequestDto request, CancellationToken cancellationToken)
    {
        if (request.ContextPropertyId is > 0) return request.ContextPropertyId;
        if (request.ContextLeaseId is > 0)
            return await _dataContext.Leases.AsNoTracking()
                .Where(lease => lease.Id == request.ContextLeaseId && !lease.IsDeleted &&
                    lease.Unit.Property.OrganizationId == organizationId && !lease.Unit.Property.IsDeleted)
                .Select(lease => (long?)lease.Unit.PropertyId).SingleOrDefaultAsync(cancellationToken);
        if (request.ContextMaintenanceRequestId is > 0)
            return await _dataContext.MaintenanceRequests.AsNoTracking()
                .Where(item => item.Id == request.ContextMaintenanceRequestId &&
                    item.Property.OrganizationId == organizationId && !item.Property.IsDeleted)
                .Select(item => (long?)item.PropertyId).SingleOrDefaultAsync(cancellationToken);
        if (request.ContextListingId is > 0)
            return await _dataContext.Listings.AsNoTracking()
                .Where(item => item.Id == request.ContextListingId && item.OrganizationId == organizationId &&
                    !item.Property.IsDeleted)
                .Select(item => (long?)item.PropertyId).SingleOrDefaultAsync(cancellationToken);
        if (request.ContextHandoffChecklistId is > 0)
            return await _dataContext.LeaseTransitionChecklists.AsNoTracking()
                .Where(item => item.Id == request.ContextHandoffChecklistId && item.OrganizationId == organizationId &&
                    item.Property.OrganizationId == organizationId && !item.Property.IsDeleted)
                .Select(item => (long?)item.PropertyId).SingleOrDefaultAsync(cancellationToken);
        return null;
    }

    private async Task<(WrenPropertyContextChoiceDto? Choice, string? Error, long? PropertyId)> CheckPropertyContextAsync(
        WrenConversation conversation, long? pagePropertyId, long? confirmedPropertyId, string input, CancellationToken cancellationToken)
    {
        if (pagePropertyId is not > 0 || AsksAboutPortfolio(input)) return (null, null, pagePropertyId);
        var chatId = conversation.PropertyId ?? (await ReadPropertyFocusAsync(conversation, cancellationToken))?.PropertyId;
        if (chatId is not > 0 || chatId == pagePropertyId) return (null, null, pagePropertyId);

        var properties = await ReadablePropertyViews(conversation.OrganizationId, null)
            .Where(item => item.Id == chatId || item.Id == pagePropertyId).ToListAsync(cancellationToken);
        var prior = properties.SingleOrDefault(item => item.Id == chatId);
        var current = properties.SingleOrDefault(item => item.Id == pagePropertyId);
        if (prior == null || current == null)
            return (null, "I couldn't verify both properties in this workspace. Open the property you mean or tell me its name.", null);

        if (confirmedPropertyId == prior.Id) return (null, null, prior.Id);
        if (!RelativePropertyReference.IsMatch(input))
        {
            var named = await FindNamedPropertyMentionAsync(conversation.OrganizationId, null, input, cancellationToken);
            if (named?.Properties is [var specified] && (specified.Id == prior.Id || !conversation.PropertyId.HasValue))
                return (null, null, specified.Id);
        }

        static string Label(Dtos.Property.LoadPropertyDto property, string fallback) =>
            SafeMaintenanceLabel(property.Name, true) ?? SafeMaintenanceLabel(property.StreetAddress, true) ?? fallback;
        return (new(prior.Id, Label(prior, "the chat's property"), current.Id, Label(current, "the open property")), null, null);
    }

    private async Task<bool> CanSelectPropertyContextAsync(WrenConversation conversation, WrenPropertyContextChoiceDto? choice,
        long? pagePropertyId, long? selectedPropertyId, CancellationToken cancellationToken)
    {
        if (choice == null || pagePropertyId != choice.PagePropertyId ||
            (selectedPropertyId != choice.ChatPropertyId && selectedPropertyId != choice.PagePropertyId)) return false;

        var chatId = conversation.PropertyId ?? (await ReadPropertyFocusAsync(conversation, cancellationToken))?.PropertyId;
        // A retried turn can find the property already switched if its user message was saved.
        if (chatId != choice.ChatPropertyId && !(chatId == choice.PagePropertyId && selectedPropertyId == chatId)) return false;

        return await ReadablePropertyViews(conversation.OrganizationId, selectedPropertyId).AnyAsync(cancellationToken);
    }

    private async Task DeclinePendingActionsForPropertySwitchAsync(WrenConversation conversation, CancellationToken cancellationToken)
    {
        var pending = await _dataContext.WrenActionConfirmations.Where(item => item.ConversationId == conversation.Id &&
            item.OrganizationId == conversation.OrganizationId && item.UserId == conversation.UserId && item.Status == "pending")
            .ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var confirmation in pending)
        {
            confirmation.Status = "declined";
            confirmation.ResolvedAt = now;
            confirmation.ResolutionMessage = "This confirmation was cleared when the chat switched properties.";
        }
    }

    private async Task<(PropertyFocus? Focus, string? Error)> ResolvePropertyReadFocusAsync(WrenConversation conversation,
        long? contextPropertyId, bool portfolio, CancellationToken cancellationToken, NamedPropertyMention? mention = null)
    {
        if (portfolio) return (new PropertyFocus(null), null);
        if (mention is { Properties.Count: > 1 })
            return (null, "I found more than one matching property. Which property should I check? You can use its street address.");

        // An explicit, authorized property name is more specific than the chat's pinned
        // property. Do not silently answer a request for "Victoria Avenue" with data for
        // Shannon House merely because the conversation began there.
        if (mention is { Properties.Count: 1 }) return (new PropertyFocus(mention.Properties[0].Id), null);
        if (conversation.PropertyId is { } pinnedId) return (new PropertyFocus(pinnedId), null);

        var focus = await ReadPropertyFocusAsync(conversation, cancellationToken);
        if (focus == null && contextPropertyId is > 0) focus = new PropertyFocus(contextPropertyId);
        if (focus?.PropertyId is { } propertyId &&
            !await ReadablePropertyViews(conversation.OrganizationId, propertyId).AnyAsync(cancellationToken))
            return (null, "That property is no longer available in this workspace. Which property should I check?");

        return (focus, null);
    }

    private async Task<PropertyFocus?> ReadPropertyFocusAsync(WrenConversation conversation, CancellationToken cancellationToken)
    {
        const string focusMarker = "\"" + PropertyFocusReceiptKey + "\":";
        const string routeMarker = "\"Route\":\"" + PropertyPageRoutePrefix;
        var receipts = await _dataContext.WrenMessages.AsNoTracking()
            .Where(message => message.ConversationId == conversation.Id && message.Role == "assistant" &&
                message.Conversation.OrganizationId == conversation.OrganizationId && message.Conversation.UserId == conversation.UserId &&
                message.ResponseJson != null && (message.ResponseJson.Contains(focusMarker) || message.ResponseJson.Contains(routeMarker)))
            .OrderByDescending(message => message.CreatedAt).ThenByDescending(message => message.Id)
            .Select(message => message.ResponseJson!).Take(12).ToListAsync(cancellationToken);

        return receipts.Select(ReadPropertyFocusReceipt).FirstOrDefault(focus => focus != null);
    }

    private static PropertyFocus? ReadPropertyFocusReceipt(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var receipt = document.RootElement;
            if (receipt.ValueKind != JsonValueKind.Object) return null;
            if (receipt.TryGetProperty(PropertyFocusReceiptKey, out var focus))
            {
                if (focus.ValueKind == JsonValueKind.Null) return new PropertyFocus(null);
                if (focus.ValueKind == JsonValueKind.Number && focus.TryGetInt64(out var propertyId) && propertyId > 0)
                    return new PropertyFocus(propertyId);
            }

            // Property navigation was already generated on the server and saved in older receipts.
            if (receipt.TryGetProperty("Navigation", out var navigation) && navigation.ValueKind == JsonValueKind.Object &&
                navigation.TryGetProperty("Route", out var route) && route.ValueKind == JsonValueKind.String &&
                route.GetString() is { } path)
                return PropertyFocusFromNavigation(path);
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PropertyFocus? PropertyFocusFromNavigation(string? route)
    {
        if (route == "/landlord/properties") return new PropertyFocus(null);
        if (route == null || !route.StartsWith(PropertyPageRoutePrefix, StringComparison.Ordinal)) return null;
        var propertyPath = route.AsSpan(PropertyPageRoutePrefix.Length);
        var query = propertyPath.IndexOf('?');
        if (query >= 0) propertyPath = propertyPath[..query];
        return long.TryParse(propertyPath, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? new PropertyFocus(id) : null;
    }
}
