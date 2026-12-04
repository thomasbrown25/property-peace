using brownstone_hub_api.Data;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AccountExport;

public sealed class AccountExportService(DataContext db)
{
    internal async Task<AccountExportFile> CreateAsync(long organizationId, AccountExportFormat format, CancellationToken ct)
    {
        // Keep archived properties and leases so historical financial records retain their links.
        var properties = db.Properties.AsNoTracking().Where(x => x.OrganizationId == organizationId);
        // Legacy child records can lack an organization ID. Their parent must confirm ownership.
        var units = db.Units.AsNoTracking().Where(x => (x.OrganizationId == organizationId || x.OrganizationId == null)
            && properties.Any(property => property.Id == x.PropertyId));
        var leases = db.Leases.AsNoTracking().Where(x => (x.OrganizationId == organizationId || x.OrganizationId == null)
            && units.Any(unit => unit.Id == x.UnitId));
        var tenants = db.Tenants.AsNoTracking().Where(x => x.OrganizationId == organizationId && !x.IsDeleted);

        AccountExportTable[] tables =
        [
            await AccountExportTable.LoadAsync("properties", properties.OrderBy(x => x.Id).Select(x => new
            {
                x.Id, x.Name, x.StreetAddress, x.City, x.State, x.ZipCode, PropertyType = x.PropertyType.ToString(),
                x.Description, x.YearBuilt, x.TargetRent, x.TargetDeposit, x.TimeZoneId, x.IsDeleted
            }), ct),
            await AccountExportTable.LoadAsync("units", units.OrderBy(x => x.Id).Select(x => new
            {
                x.Id, x.PropertyId, x.Name, x.Bedrooms, x.Baths, x.Type, x.SquareFeet, x.IsOccupied,
                RentalMode = x.RentalMode.ToString()
            }), ct),
            await AccountExportTable.LoadAsync("tenants", tenants.OrderBy(x => x.Id).Select(x => new
            {
                x.Id, FirstName = x.Firstname, LastName = x.Lastname, x.Email, x.PhoneNumber,
                UnitId = units.Any(unit => unit.Id == x.UnitId) ? x.UnitId : null, x.CreatedAt
            }), ct),
            await AccountExportTable.LoadAsync("leases", leases.OrderBy(x => x.Id).Select(x => new
            {
                x.Id, x.UnitId, x.Name, x.StartDate, x.EndDate, x.RentAmount, x.DepositAmount,
                x.RentFrequency, x.RentDueDay, x.IsActive, x.IsDeleted
            }), ct),
            await AccountExportTable.LoadAsync("tenantLeases", db.TenantLeases.AsNoTracking()
                .Where(x => tenants.Any(tenant => tenant.Id == x.TenantId) && leases.Any(lease => lease.Id == x.LeaseId))
                .OrderBy(x => x.LeaseId).ThenBy(x => x.TenantId).Select(x => new { x.LeaseId, x.TenantId }), ct),
            await AccountExportTable.LoadAsync("payments", db.Payments.AsNoTracking()
                .Where(x => (x.OrganizationId == organizationId || x.OrganizationId == null)
                    && leases.Any(lease => lease.Id == x.LeaseId && lease.Unit.PropertyId == x.PropertyId))
                .OrderBy(x => x.Id).Select(x => new
                {
                    x.Id, x.PropertyId, x.LeaseId, x.Amount, x.PaymentDate, x.Method, x.Status,
                    TenantId = tenants.Any(tenant => tenant.Id == x.TenantId) ? x.TenantId : null,
                    Type = x.FeeId.HasValue ? "Lease fee" : x.DepositId.HasValue ? "Deposit" : "Rent",
                    Reference = x.StripePaymentIntentId == null ? x.Reference : null
                }), ct),
            await AccountExportTable.LoadAsync("expenses", db.Expenses.AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && properties.Any(property => property.Id == x.PropertyId)
                    && (!x.UnitId.HasValue || units.Any(unit => unit.Id == x.UnitId && unit.PropertyId == x.PropertyId)))
                .OrderBy(x => x.Id).Select(x => new
                {
                    x.Id, x.PropertyId, x.UnitId, x.Name, x.Category, x.Amount, x.ExpenseDate, x.PaymentMethod,
                    Vendor = x.VendorEntity != null && x.VendorEntity.OrganizationId == organizationId ? x.VendorEntity.Name : x.Vendor,
                    x.IsTaxDeductible, x.BillDate, x.DueDate, x.IsPaid, x.PaidDate, x.BillNumber
                }), ct),
            await AccountExportTable.LoadAsync("deposits", db.Deposits.AsNoTracking()
                .Where(x => (x.OrganizationId == organizationId || x.OrganizationId == null) && leases.Any(lease => lease.Id == x.LeaseId))
                .OrderBy(x => x.Id).Select(x => new
                {
                    x.Id, x.LeaseId, x.Amount, x.ReceivedDate, x.RefundedDate, x.RefundAmount, x.HeldInEscrow
                }), ct),
            await AccountExportTable.LoadAsync("leaseFees", db.LeaseFees.AsNoTracking()
                .Where(x => (x.OrganizationId == organizationId || x.OrganizationId == null) && leases.Any(lease => lease.Id == x.LeaseId))
                .OrderBy(x => x.Id).Select(x => new { x.Id, x.LeaseId, x.Name, x.Amount, x.DueDate, x.IsLateFee }), ct)
        ];

        return AccountExportFile.Create(tables, format, ct);
    }
}
