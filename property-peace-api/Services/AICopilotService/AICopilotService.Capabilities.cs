using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Services.WrenActions;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private static readonly Regex RenewalCapabilityQuestion = new(
        @"(?:^|[.!?—]\s*)(?:can|are)\s+you\s+(?:actually\s+)?(?:able\s+to\s+)?renew\s+(?:a\s+lease|leases)(?:,?\s+or\s+not)?\s*\?*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static WrenChatResponseDto? ReadRenewalCapability(string input) =>
        RenewalCapabilityQuestion.IsMatch(input) ? new()
        {
            Content = "No, a general request can’t renew a lease. When I can verify the lease and renewal terms, I can prepare a renewal for your confirmation.",
            ConversationTitle = "Lease renewal capability"
        } : null;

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
        // Only advertise mutations with a completed, user-facing Wren flow. Other
        // action-policy entries are authorization primitives or incomplete routes;
        // listing them here makes Wren promise functionality it cannot fulfill.
        var changes = new (string Action, string Description)[]
        {
            (WrenActionTypes.CreateRentPayment, "record manual rent payments"),
            (WrenActionTypes.RecordExpense, "record expenses")
        };

        var availableLookups = lookups.Where(item => WrenActionPolicy.Authorize(item.Action, organization, membership).IsAvailable)
            .Select(item => item.Description).ToList();
        var canReadFinances = WrenActionPolicy.Authorize(WrenActionTypes.ReadFinances, organization, membership).IsAvailable;
        var canReadRentPayments = WrenActionPolicy.Authorize(WrenActionTypes.ReadRentPayments, organization, membership).IsAvailable;
        if (canReadFinances && canReadRentPayments)
            availableLookups.Add("scheduled rent and cash reconciliation from the dashboard");
        var availableChanges = changes.Where(item => CanConfirm(item.Action)).Select(item => item.Description).ToList();
        var content = "I can answer general property-management questions.";
        if (availableLookups.Count > 0)
            content += $" I can open supported pages and look up the records you can access here, including {FormatCapabilityList(availableLookups)}.";
        if (canReadFinances)
            content += " I can draft monthly financial reports using those records.";
        if (WrenActionPolicy.Authorize(WrenActionTypes.DraftLeaseOutreach, organization, membership).IsAvailable &&
            canReadRentPayments)
            content += " I can draft tenant emails about overdue rent at a named property for your review.";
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
