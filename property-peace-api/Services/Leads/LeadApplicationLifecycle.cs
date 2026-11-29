using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Application;
using brownstone_hub_api.Enums;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.Leads;

internal static class LeadApplicationLifecycle
{
    public static async Task LockForApplicationAsync(DataContext db, long applicationId)
    {
        if (!db.Database.IsSqlServer()) return;

        await db.Database.SqlQuery<long>(
            $"SELECT Id AS Value FROM [leasing].[Leads] WITH (UPDLOCK, HOLDLOCK) WHERE RentalApplicationId = {applicationId}")
            .SingleOrDefaultAsync();
    }

    public static async Task MarkSubmittedAsync(DataContext db, LoadRentalApplicationDto application)
    {
        if (application.Status != EApplicationStatus.Submitted || application.SubmittedAt is not DateTime submittedAt)
            return;

        var lead = await db.Leads.SingleOrDefaultAsync(x => x.RentalApplicationId == application.Id &&
            x.OrganizationId == application.OrganizationId && x.PropertyId == application.PropertyId &&
            x.UnitId == application.UnitId);
        if (lead is null || lead.Status == LeadStatus.Applied && lead.AppliedAtUtc == submittedAt)
            return;

        lead.Status = LeadStatus.Applied;
        lead.AppliedAtUtc = submittedAt;
        lead.UpdatedAtUtc = submittedAt;
        await db.SaveChangesAsync();
    }
}
