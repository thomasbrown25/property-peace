using brownstone_hub_api.Models;

namespace brownstone_hub_api.Utils;

internal static class LeaseTenantAssignments
{
    public static IEnumerable<TenantLease> ForLease(Lease lease)
    {
        var organizationId = lease.Unit?.Property?.OrganizationId ?? lease.OrganizationId;
        return lease.TenantLeases.Where(link => link.Tenant is { IsDeleted: false } tenant &&
            (tenant.OrganizationId.HasValue ? tenant.OrganizationId == organizationId : tenant.UnitId == lease.UnitId));
    }
}
