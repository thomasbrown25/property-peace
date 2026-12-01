using brownstone_hub_api.Services.WrenActions;
using System.Text.RegularExpressions;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private sealed record PageDestination(string Destination, string? Filter, string Label, string Route, string ReadAction, string? PropertyTab = null)
    {
        public bool SupportsPropertyScope => PropertyTab != null || Destination is "leases" or "finances";

        public string RouteFor(long? propertyId) => PropertyTab != null
            ? PropertyTabRoute(Route, propertyId, PropertyTab)
            : PropertyFilteredRoute(Route, propertyId);
    }

    private static string PropertyFilteredRoute(string route, long? propertyId) => propertyId.HasValue
        ? FormattableString.Invariant($"{route}{(route.Contains('?') ? '&' : '?')}propertyId={propertyId.Value}")
        : route;

    private static string PropertyTabRoute(string globalRoute, long? propertyId, string tab) => propertyId is { } id
        ? FormattableString.Invariant($"/landlord/property/{id}?tab={tab}")
        : globalRoute;

    // The model sees only destination/filter pairs and their labels. Routes and access rules stay here.
    private static readonly PageDestination[] PageDestinations =
    [
        new("properties", null, "the properties page", "/landlord/properties", WrenActionTypes.ReadPortfolio),
        new("leases", null, "the leases page", "/landlord/leases", WrenActionTypes.ReadLeasesApplications, "leases"),
        new("leases", "overdue", "leases with overdue rent (rent collection)", "/landlord/leases?view=overdue", WrenActionTypes.ReadRentPayments),
        new("leases", "renewals", "lease renewals", "/landlord/leases?view=renewals", WrenActionTypes.ReadLeasesApplications),
        new("leases", "history", "lease history", "/landlord/leases?view=history", WrenActionTypes.ReadLeasesApplications),
        new("leases", "not-started", "leases that haven’t started", "/landlord/leases?view=notStarted", WrenActionTypes.ReadLeasesApplications),
        new("leases", "active", "active leases", "/landlord/leases?view=active", WrenActionTypes.ReadLeasesApplications),
        new("leases", "agreements", "the lease agreements page", "/landlord/leases?tab=agreements", WrenActionTypes.ReadLeasesApplications),
        new("tenants", null, "the tenant directory", "/landlord/tenants", WrenActionTypes.ReadTenantContacts, "tenants"),
        new("finances", null, "the Accounting workspace", "/landlord/finances", WrenActionTypes.ReadPortfolio),
        new("finances", "payments", "rent payments", "/landlord/finances?tab=payments", WrenActionTypes.ReadRentPayments, "payments"),
        new("finances", "expenses", "expenses", "/landlord/finances?tab=expenses", WrenActionTypes.ReadPortfolio, "expenses"),
        new("maintenance", null, "the maintenance requests page", "/landlord/maintenances", WrenActionTypes.ReadMaintenance, "maintenances"),
        new("listings", null, "the rental listings page", "/landlord/listings", WrenActionTypes.ReadPortfolio, "listings"),
        new("listings", "applications", "rental applications", "/landlord/listings?tab=applications", WrenActionTypes.ReadLeasesApplications, "applications"),
        new("calendar", null, "the calendar and task schedule", "/landlord/calendar", WrenActionTypes.ReadPortfolio),
        new("documents", null, "the documents page", "/landlord/documents", WrenActionTypes.ReadPortfolio, "documents"),
        new("vendors", null, "the vendors and contractors page", "/landlord/vendors", WrenActionTypes.ReadVendors),
        new("checklists", null, "the move-in and move-out checklists page", "/landlord/checklists", WrenActionTypes.ReadPortfolio, "checklists"),
        new("announcements", null, "the announcements page", "/landlord/announcements", WrenActionTypes.ReadPortfolio),
        new("messages", null, "the tenant conversations inbox", "/landlord/chat", WrenActionTypes.ReadUrgentMessages),
        new("messages", "urgent", "urgent tenant messages", "/landlord/urgent-messages", WrenActionTypes.ReadUrgentMessages),
        new("settings", null, "settings", "/landlord/settings", WrenActionTypes.ReadPortfolio, "settings"),
        new("settings", "account", "account and workspace settings", "/landlord/settings", WrenActionTypes.ReadPortfolio),
        new("settings", "payments", "payment settings", "/landlord/settings?tab=payments", WrenActionTypes.ReadRentPayments),
        new("dashboard", null, "the landlord dashboard", "/landlord/dashboard", WrenActionTypes.ReadPortfolio),
        new("portfolio-summary", null, "the portfolio summary", "/landlord/portfolio-summary", WrenActionTypes.ReadPortfolio),
        new("activity", null, "recent activity", "/landlord/activity", WrenActionTypes.ReadPortfolio),
        new("reports", null, "the reports dashboard", "/landlord/reports", WrenActionTypes.ReadPortfolio),
        new("reports", "occupancy", "the occupancy report", "/landlord/reports/occupancy", WrenActionTypes.ReadPortfolio),
        new("reports", "financial", "financial reports", "/landlord/reports/financial", WrenActionTypes.ReadRentPayments),
        new("reports", "tax", "the tax center", "/landlord/accounting/tax-center", WrenActionTypes.ReadRentPayments),
        new("bookings", null, "short-stay bookings", "/landlord/bookings", WrenActionTypes.ReadPortfolio),
        new("priorities", null, "the priorities page", "/landlord/priorities", WrenActionTypes.ReadPortfolio),
        new("tools", null, "landlord tools", "/landlord/tools", WrenActionTypes.ReadPortfolio),
        new("help", null, "the help center", "/landlord/help", WrenActionTypes.ReadPortfolio),
        new("notifications", null, "notifications", "/landlord/notifications", WrenActionTypes.ReadPortfolio),
        new("appearance", null, "appearance settings", "/landlord/appearance", WrenActionTypes.ReadPortfolio),
        new("property-setup", null, "the add-property form", "/landlord/property-add-workflow", WrenActionTypes.ReadPortfolio),
        new("lease-builder", null, "the lease builder", "/landlord/leases/builder", WrenActionTypes.ReadLeasesApplications),
        new("new-maintenance", null, "the new maintenance request form", "/landlord/maintenances/add", WrenActionTypes.ReadMaintenance),
        new("new-listing", null, "the new listing form", "/landlord/listings/add", WrenActionTypes.ReadPortfolio),
        new("new-expense", null, "the add-expense form", "/landlord/expense/add-workflow", WrenActionTypes.ReadRentPayments),
        new("record-payment", null, "the record-payment form", "/landlord/payments/record", WrenActionTypes.ReadRentPayments)
    ];

    private static readonly string PageDestinationChoices = string.Join('\n', PageDestinations.Select(page =>
        $"- {page.Destination} / {page.Filter ?? "null"}: {page.Label}"));

    // These requests may otherwise be handled as direct rent or maintenance reports.
    private static readonly Regex PageLocationRequest = new(
        @"\b(?:show\s+me\s+where|where\s+(?:do|can|should|would)\s+(?:i|we)\s+(?:go|find|see|view))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex PageOpeningRequest = new(
        @"(?:^|[.!?]\s+)\s*(?:(?:can|could|would|will)\s+(?:you|we|i)\s+|let['’]?s\s+)?(?:please\s+)?(?:open|go\s+to|navigate\s+to|take\s+me\s+to|pull\s+up|bring\s+up)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex WorkflowFormRequest = new(@"\b(?:form|wizard|builder)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static bool HasPageForUnavailableCapability(string capability) => capability is
        "checklist" or "expense and receipt" or "document" or "electronic signature" or
        "listing" or "calendar and reminder" or "vendor and work order" or "team and permission";

    public sealed class WrenOpenPageRequest
    {
        public string? Destination { get; set; }
        public string? Filter { get; set; }
    }
}
