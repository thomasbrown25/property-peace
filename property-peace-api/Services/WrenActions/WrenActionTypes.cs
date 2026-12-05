namespace brownstone_hub_api.Services.WrenActions;

/// <summary>
/// Immutable server-issued action identifiers. Model output and client instructions must never
/// be treated as action identifiers unless they exactly match this allowlist.
/// </summary>
public static class WrenActionTypes
{
    public const string ReadPortfolio = "read.portfolio";
    public const string ReadRentPayments = "read.rent_payments";
    public const string ReadMaintenance = "read.maintenance";
    public const string ReadLeasesApplications = "read.leases_applications";
    public const string ReadUrgentMessages = "read.urgent_messages";
    public const string ReadTenantContacts = "read.tenant_contacts";
    public const string ReadVendors = "read.vendors";
    public const string ReadFinances = "read.finances";

    public const string CreateMaintenanceRequest = "maintenance.request.create";
    public const string EditMaintenanceRequest = "maintenance.request.edit";
    public const string DeleteMaintenanceRequest = "maintenance.request.delete";
    public const string UpdateMaintenanceStatus = "maintenance.request.status.update";
    public const string AssignMaintenanceVendor = "maintenance.request.vendor.assign";
    public const string RenameProperty = "property.name.rename";
    public const string UpdateProperty = "property.update";
    public const string UpdateUnit = "unit.update";
    public const string CreateLease = "lease.create";
    public const string RenewLease = "lease.renew";
    public const string RecordExpense = "expense.record";
    public const string PublishListing = "listing.publish";
    public const string UpdateChecklistCondition = "checklist.condition.update";
    public const string CreateRentPayment = "payment.manual.create";
    public const string UpdateRentPayment = "payment.manual.update";
    public const string DeleteRentPayment = "payment.manual.delete";
    public const string DraftMaintenanceTroubleshooting = "maintenance.troubleshooting.draft";
    public const string RecordMaintenanceTroubleshootingOutcome = "maintenance.troubleshooting.outcome.record";
    public const string DraftLeadFollowUp = "lead.follow_up.draft";
    public const string DraftLeaseOutreach = "lease.outreach.draft";
    public const string SendTenantMessage = "tenant.message.send";

    public const string CollectionsForceFollowUp = "collections.force_followup.lease";
    public const string CollectionsOrganizationFollowUp = "collections.follow_up.organization";
    public const string ScreeningDecision = "screening.decision";
    public const string ScreeningAdverseAction = "screening.adverse_action";
    public const string AccountingExplanation = "accounting.explanation";

    public const string ArbitraryMessageInstruction = "instruction.message.arbitrary";
    public const string ArbitraryDocumentInstruction = "instruction.document.arbitrary";

    public static IReadOnlyList<string> All { get; } =
    [
        ReadPortfolio,
        ReadRentPayments,
        ReadMaintenance,
        ReadLeasesApplications,
        ReadUrgentMessages,
        ReadTenantContacts,
        ReadVendors,
        ReadFinances,
        CreateMaintenanceRequest,
        EditMaintenanceRequest,
        DeleteMaintenanceRequest,
        UpdateMaintenanceStatus,
        AssignMaintenanceVendor,
        RenameProperty,
        UpdateProperty,
        UpdateUnit,
        CreateLease,
        RenewLease,
        RecordExpense,
        PublishListing,
        UpdateChecklistCondition,
        CreateRentPayment,
        UpdateRentPayment,
        DeleteRentPayment,
        DraftMaintenanceTroubleshooting,
        RecordMaintenanceTroubleshootingOutcome,
        DraftLeadFollowUp,
        DraftLeaseOutreach,
        SendTenantMessage,
        CollectionsForceFollowUp,
        CollectionsOrganizationFollowUp,
        ScreeningDecision,
        ScreeningAdverseAction,
        AccountingExplanation,
        ArbitraryMessageInstruction,
        ArbitraryDocumentInstruction
    ];
}
