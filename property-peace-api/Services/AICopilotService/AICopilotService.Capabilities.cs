using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Services.WrenActions;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private static readonly Regex WrenCapabilityQuestion = new(
        @"^\s*(?:(?:hey[, ]+)?wren(?:\s+ai)?[, ]+)?
        (?:what\s+can\s+(?:you|wren(?:\s+ai)?)(?:\s+(?:actually|currently))?\s+(?:do|help\s+(?:me\s+)?with)
          |how\s+can\s+(?:you|wren(?:\s+ai)?)\s+help(?:\s+me)?
          |what\s+are\s+your\s+capabilities)
        (?:\s+(?:for\s+me|right\s+now|currently|today|here|in\s+this\s+workspace|based\s+on\s+my\s+(?:access|permissions)))*\s*[?.!]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace | RegexOptions.NonBacktracking);

    private async Task<WrenChatResponseDto> DescribeWrenCapabilitiesAsync(long organizationId, long userId,
        CancellationToken cancellationToken)
    {
        var (organization, membership) = await ReadWrenAuthorityAsync(organizationId, userId, cancellationToken);

        var lookups = new (string Action, string Description)[]
        {
            (WrenActionTypes.ReadPortfolio, "portfolio summaries, property and unit details, and current rent roll"),
            (WrenActionTypes.ReadTenantContacts, "the tenant directory and tenant contact details"),
            (WrenActionTypes.ReadLeasesApplications, "leases, lease history, and rental applications"),
            (WrenActionTypes.ReadRentPayments, "rent payments, charges, and collection history"),
            (WrenActionTypes.ReadMaintenance, "maintenance requests"),
            (WrenActionTypes.ReadUrgentMessages, "urgent tenant conversations"),
            (WrenActionTypes.ReadPortfolio, "listings, calendar tasks, document listings, announcements, and move-in or move-out checklists"),
            (WrenActionTypes.ReadFinances, "income, paid expenses, and recorded security deposits"),
            (WrenActionTypes.ReadVendors, "vendors")
        };
        var changes = new (string Action, string Description)[]
        {
            (WrenActionTypes.CreateMaintenanceRequest, "create maintenance requests"),
            (WrenActionTypes.EditMaintenanceRequest, "edit request details"),
            (WrenActionTypes.UpdateMaintenanceStatus, "change maintenance status"),
            (WrenActionTypes.AssignMaintenanceVendor, "assign vendors"),
            (WrenActionTypes.DeleteMaintenanceRequest, "remove eligible maintenance requests"),
            (WrenActionTypes.CreateRentPayment, "record manual rent payments"),
            (WrenActionTypes.UpdateRentPayment, "edit manual rent payments"),
            (WrenActionTypes.DeleteRentPayment, "delete eligible manual rent payments"),
            (WrenActionTypes.RecordExpense, "record expenses"),
            (WrenActionTypes.PublishListing, "publish listings"),
            (WrenActionTypes.CreateLease, "create leases"),
            (WrenActionTypes.RenewLease, "renew leases"),
            (WrenActionTypes.UpdateProperty, "edit property details"),
            (WrenActionTypes.UpdateUnit, "edit unit details")
        };

        var availableLookups = lookups.Where(item => WrenActionPolicy.Authorize(item.Action, organization, membership).IsAvailable)
            .Select(item => item.Description).ToList();
        var availableChanges = changes.Where(item => CanConfirm(item.Action)).Select(item => item.Description).ToList();
        var content = "I can answer general property-management questions.";
        if (availableLookups.Count > 0)
            content += $" I can open supported pages and look up the records you can access here, including {FormatCapabilityList(availableLookups)}.";
        if (WrenActionPolicy.Authorize(WrenActionTypes.ReadFinances, organization, membership).IsAvailable)
            content += " I can draft monthly financial reports using those records.";
        if (WrenActionPolicy.Authorize(WrenActionTypes.DraftLeaseOutreach, organization, membership).IsAvailable)
            content += " I can draft tenant emails for your review.";
        if (availableChanges.Count > 0)
            content += $"\n\nWith your confirmation, I can {FormatCapabilityList(availableChanges)}.";

        return new() { Content = content, ConversationTitle = "What Wren can do" };

        bool CanConfirm(string actionType)
        {
            var authorization = WrenActionPolicy.Authorize(actionType, organization, membership);
            return authorization.IsAvailable && authorization.Action.ConfirmationRequired && _maintenanceCommands != null &&
                ((_maintenanceApi != null && MaintenanceConfirmationOperation(actionType) != null) ||
                 (_paymentService != null && PaymentConfirmationOperation(actionType) != null) ||
                 (actionType == WrenActionTypes.RecordExpense && _expenseService != null) ||
                 (actionType == WrenActionTypes.PublishListing && _listingPublication != null) ||
                 (_leaseService != null && _propertyService != null && _unitService != null && LeasePropertyConfirmationOperation(actionType) != null));
        }
    }

    private static string FormatCapabilityList(IReadOnlyList<string> values) => values.Count switch
    {
        1 => values[0],
        2 => $"{values[0]} and {values[1]}",
        _ => $"{string.Join(", ", values.Take(values.Count - 1))}, and {values[^1]}"
    };
}
