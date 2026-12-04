using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Tenant;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.Leases;
using brownstone_hub_api.Repositories.Properties;
using brownstone_hub_api.Repositories.Tenants;
using brownstone_hub_api.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace brownstone_hub_api.Tests.Repositories.Tenants
{
    public class TenantRepositoryTests : IDisposable
    {
        private readonly DataContext _context;
        private readonly TenantRepository _repo;

        public TenantRepositoryTests()
        {
            _context = DbContextFactory.Create();
            _repo = new TenantRepository(_context, MapperFactory.Create());
        }

        public void Dispose() => _context.Dispose();

        [Fact]
        public async Task DeleteTenant_SoftDeletesTenantAndPreservesAccountAndLeaseAccess()
        {
            var user = new User
            {
                Id = 100,
                FirstName = "Terry",
                LastName = "Tenant",
                Email = "tenant@example.com",
                PasswordHash = [1, 2, 3],
            };
            var tenant = new Tenant
            {
                Id = 200,
                Firstname = "Terry",
                Lastname = "Tenant",
                Email = "tenant@example.com",
                PhoneNumber = "555-0100",
                UserId = user.Id,
                OrganizationId = 10,
                UnitId = 300,
            };
            var lease = new Lease
            {
                Id = 400,
                UnitId = 300,
                OrganizationId = 10,
            };

            _context.Users.Add(user);
            _context.Tenants.Add(tenant);
            _context.Leases.Add(lease);
            _context.TenantLeases.Add(new TenantLease
            {
                TenantId = tenant.Id,
                LeaseId = lease.Id,
            });
            await _context.SaveChangesAsync();

            var deleted = await _repo.DeleteTenant(tenant.Id);

            deleted.Should().NotBeNull();

            var tenantInDb = await _context.Tenants.FindAsync(tenant.Id);
            tenantInDb.Should().NotBeNull();
            tenantInDb!.IsDeleted.Should().BeTrue();
            tenantInDb.DeletedAt.Should().NotBeNull();
            tenantInDb.UserId.Should().Be(user.Id);
            tenantInDb.Email.Should().Be("tenant@example.com");
            tenantInDb.PhoneNumber.Should().Be("555-0100");

            (await _context.Users.FindAsync(user.Id)).Should().NotBeNull();
            _context.TenantLeases.Should().ContainSingle(tl => tl.TenantId == tenant.Id && tl.LeaseId == lease.Id);

            var leaseIds = await _repo.GetLeasesByTenantUserId(user.Id);
            leaseIds.Should().ContainSingle().Which.Should().Be(lease.Id);
        }

        [Fact]
        public async Task GetAllTenantsByOrganizationId_LoadsAssignedLeaseHomeWhenTenantHasNoUnit()
        {
            const long organizationId = 10;
            var property = new Property { Id = 100, Name = "Cedar House", OrganizationId = organizationId };
            var unit = new Unit { Id = 200, Name = "Unit A", PropertyId = property.Id };
            var tenant = new Tenant { Id = 300, Firstname = "Terry", Lastname = "Tenant", OrganizationId = organizationId };
            var lease = new Lease
            {
                Id = 400,
                UnitId = unit.Id,
                OrganizationId = organizationId,
                StartDate = new DateTime(2026, 2, 1),
                EndDate = new DateTime(2027, 2, 1),
            };
            _context.AddRange(property, unit, tenant, lease, new TenantLease { TenantId = tenant.Id, LeaseId = lease.Id });
            await _context.SaveChangesAsync();
            _context.ChangeTracker.Clear();

            var directoryTenant = (await _repo.GetAllTenantsByOrganizationId(organizationId)).Single();

            directoryTenant.LeaseId.Should().Be(lease.Id);
            directoryTenant.PropertyId.Should().Be(property.Id);
            directoryTenant.PropertyName.Should().Be(property.Name);
            directoryTenant.UnitName.Should().Be(unit.Name);
            directoryTenant.LeaseStartDate.Should().Be(lease.StartDate);
            directoryTenant.LeaseEndDate.Should().Be(lease.EndDate);
        }

        [Fact]
        public async Task Lease_assignment_reads_include_explicit_links_independently_of_current_unit()
        {
            const long organizationId = 10;
            var today = DateTime.UtcNow.Date;
            var property = new Property { Id = 100, Name = "Cedar House", OrganizationId = organizationId };
            var unit = new Unit { Id = 200, Name = "Unit A", PropertyId = property.Id };
            var otherUnit = new Unit { Id = 201, Name = "Unit B", PropertyId = property.Id };
            var lease = new Lease
            {
                Id = 244, UnitId = unit.Id, OrganizationId = organizationId,
                StartDate = today.AddDays(-1), EndDate = today.AddYears(1)
            };
            var otherLease = new Lease
            {
                Id = 245, UnitId = otherUnit.Id, OrganizationId = organizationId,
                StartDate = today.AddDays(-1), EndDate = today.AddYears(1)
            };
            var resident = new Tenant { Id = 1, Firstname = "Resident", Lastname = "Tenant", UnitId = unit.Id, OrganizationId = organizationId };
            var tenantWithNoUnit = new Tenant { Id = 2, Firstname = "New", Lastname = "Tenant", OrganizationId = organizationId };
            var tenantInAnotherUnit = new Tenant { Id = 3, Firstname = "Moving", Lastname = "Tenant", UnitId = otherUnit.Id, OrganizationId = organizationId };
            var unlinkedResident = new Tenant { Id = 4, Firstname = "Unlinked", Lastname = "Tenant", UnitId = unit.Id, OrganizationId = organizationId };
            var deletedTenant = new Tenant { Id = 5, Firstname = "Deleted", Lastname = "Tenant", UnitId = unit.Id, OrganizationId = organizationId, IsDeleted = true };
            var foreignTenant = new Tenant { Id = 6, Firstname = "Foreign", Lastname = "Tenant", UnitId = unit.Id, OrganizationId = 20 };
            _context.AddRange(property, unit, otherUnit, lease, otherLease, resident, tenantWithNoUnit, tenantInAnotherUnit,
                unlinkedResident, deletedTenant, foreignTenant,
                new TenantLease { TenantId = resident.Id, LeaseId = lease.Id },
                new TenantLease { TenantId = tenantInAnotherUnit.Id, LeaseId = lease.Id },
                new TenantLease { TenantId = tenantWithNoUnit.Id, LeaseId = otherLease.Id },
                new TenantLease { TenantId = deletedTenant.Id, LeaseId = lease.Id },
                new TenantLease { TenantId = foreignTenant.Id, LeaseId = lease.Id });
            await _context.SaveChangesAsync();
            _context.ChangeTracker.Clear();

            var mapper = MapperFactory.Create();
            var properties = new PropertyRepository(_context, NullLogger<PropertyRepository>.Instance, mapper);
            var leases = new LeaseRepository(_context, NullLogger<LeaseRepository>.Instance, mapper);
            var portfolio = await properties.GetPropertiesByOrganizationId(organizationId);
            var list = portfolio.Single().Units.ToDictionary(item => item.Id, item => item.Lease!);
            var directory = (await _repo.GetAllTenantsByOrganizationId(organizationId)).ToDictionary(tenant => tenant.Id);

            directory[tenantWithNoUnit.Id].LeaseId.Should().Be(otherLease.Id);
            directory[tenantInAnotherUnit.Id].LeaseId.Should().Be(lease.Id);
            directory[unlinkedResident.Id].LeaseId.Should().BeNull();
            foreach (var (contract, expectedTenantIds) in new[] { (lease, new[] { 1L, 3L }), (otherLease, new[] { 2L }) })
            {
                var detail = await leases.GetLeaseById(contract.Id, organizationId);
                var roster = await _repo.GetTenantsByLeaseId(contract.Id, organizationId);
                list[contract.UnitId].AssignedTenants!.Select(tenant => tenant.Id).Should().BeEquivalentTo(expectedTenantIds);
                detail.AssignedTenants!.Select(tenant => tenant.Id).Should().BeEquivalentTo(expectedTenantIds);
                roster.Select(tenant => tenant.Id).Should().BeEquivalentTo(expectedTenantIds);
                roster.Should().OnlyContain(tenant => tenant.LeaseId == contract.Id);
            }
            list[unit.Id].Tenants.Should().Contain(tenant => tenant.Id == resident.Id);
            list[unit.Id].Tenants.Should().NotContain(tenant => tenant.Id == tenantInAnotherUnit.Id);
        }

        [Fact]
        public async Task Tenant_directory_prefers_current_unit_lease_and_ignores_deleted_links()
        {
            const long organizationId = 10;
            var today = DateTime.UtcNow.Date;
            var property = new Property { Id = 100, Name = "Cedar House", OrganizationId = organizationId };
            var unit = new Unit { Id = 200, Name = "Unit A", PropertyId = property.Id };
            var tenant = new Tenant { Id = 1, Firstname = "Riley", Lastname = "Tenant", UnitId = unit.Id, OrganizationId = organizationId };
            var tenantWithDeletedLease = new Tenant { Id = 2, Firstname = "Casey", Lastname = "Tenant", OrganizationId = organizationId };
            var expired = new Lease { Id = 241, UnitId = unit.Id, StartDate = today.AddYears(-1), EndDate = today.AddDays(-1) };
            var current = new Lease { Id = 244, UnitId = unit.Id, StartDate = today.AddDays(-1), EndDate = today.AddYears(1) };
            var deleted = new Lease { Id = 245, UnitId = unit.Id, StartDate = today, IsDeleted = true };
            _context.AddRange(property, unit, tenant, tenantWithDeletedLease, expired, current, deleted,
                new TenantLease { TenantId = tenant.Id, LeaseId = expired.Id, CreatedAt = today },
                new TenantLease { TenantId = tenant.Id, LeaseId = current.Id, CreatedAt = today.AddDays(-1) },
                new TenantLease { TenantId = tenant.Id, LeaseId = deleted.Id, CreatedAt = today.AddDays(1) },
                new TenantLease { TenantId = tenantWithDeletedLease.Id, LeaseId = deleted.Id });
            await _context.SaveChangesAsync();
            _context.ChangeTracker.Clear();

            var tenants = (await _repo.GetAllTenantsByOrganizationId(organizationId)).ToDictionary(item => item.Id);

            tenants[tenant.Id].LeaseId.Should().Be(current.Id);
            tenants[tenant.Id].LeaseStartDate.Should().Be(current.StartDate);
            tenants[tenant.Id].LeaseEndDate.Should().Be(current.EndDate);
            tenants[tenantWithDeletedLease.Id].LeaseId.Should().BeNull();
        }

        [Fact]
        public async Task GetAllTenantsByOrganizationId_ExcludesSoftDeletedTenantsFromLandlordPortfolio()
        {
            _context.Tenants.AddRange(
                new Tenant
                {
                    Id = 1,
                    Firstname = "Active",
                    Lastname = "Tenant",
                    Email = "active@example.com",
                    OrganizationId = 10,
                },
                new Tenant
                {
                    Id = 2,
                    Firstname = "Deleted",
                    Lastname = "Tenant",
                    Email = "deleted@example.com",
                    OrganizationId = 10,
                    IsDeleted = true,
                    DeletedAt = DateTime.Now,
                }
            );
            await _context.SaveChangesAsync();

            var tenants = await _repo.GetAllTenantsByOrganizationId(10);

            tenants.Should().ContainSingle();
            tenants.Single().Id.Should().Be(1);
        }

        [Fact]
        public async Task GetTenantCountByOrganizationId_ExcludesDeletedAndOtherOrganizationTenants()
        {
            _context.Tenants.AddRange(
                new Tenant { Id = 11, Firstname = "Active", Lastname = "One", OrganizationId = 10 },
                new Tenant { Id = 12, Firstname = "Active", Lastname = "Two", OrganizationId = 10 },
                new Tenant { Id = 13, Firstname = "Deleted", Lastname = "Tenant", OrganizationId = 10, IsDeleted = true },
                new Tenant { Id = 14, Firstname = "Other", Lastname = "Organization", OrganizationId = 20 });
            await _context.SaveChangesAsync();

            var count = await _repo.GetTenantCountByOrganizationId(10);

            count.Should().Be(2);
        }

        [Fact]
        public async Task PortalInviteStatus_UsesLatestPendingInviteForCurrentEmailAndOrganization()
        {
            var tenant = new Tenant
            {
                Id = 1, OrganizationId = 10, Firstname = "Terry", Lastname = "Tenant", Email = " terry@example.com "
            };
            var connected = new Tenant
            {
                Id = 2, OrganizationId = 10, Firstname = "Sam", Lastname = "Tenant", Email = "sam@example.com", UserId = 80
            };
            var phoneOnly = new Tenant
            {
                Id = 3, OrganizationId = 10, Firstname = "Jamie", Lastname = "Tenant", PhoneNumber = "555-0123"
            };
            var future = DateTime.UtcNow.AddDays(2);
            const string email = "TERRY@example.com";
            _context.Tenants.AddRange(tenant, connected, phoneOnly);
            _context.TenantInvites.AddRange(
                Invite(1, tenant.Id, 10, email, future),
                Invite(2, tenant.Id, 10, email, future),
                Invite(3, tenant.Id, 10, "old@example.com", future),
                Invite(4, tenant.Id, 20, email, future),
                Invite(5, tenant.Id, 10, email, DateTime.UtcNow.AddDays(-1)),
                Invite(6, tenant.Id, 10, email, future, isUsed: true),
                Invite(7, connected.Id, 10, connected.Email!, future),
                Invite(8, phoneOnly.Id, 10, "removed@example.com", future));
            await _context.SaveChangesAsync();

            var tenants = await _repo.GetAllTenantsByOrganizationId(10);

            PendingInviteId(tenants.Single(t => t.Id == tenant.Id)).Should().Be(2);
            PendingInviteId(tenants.Single(t => t.Id == connected.Id)).Should().BeNull();
            PendingInviteId(tenants.Single(t => t.Id == phoneOnly.Id)).Should().BeNull();
            PendingInviteId(await _repo.GetTenantById(tenant.Id, 10)).Should().Be(2);
        }

        private static TenantInvite Invite(long id, long tenantId, long organizationId, string email, DateTime expiresAt, bool isUsed = false) =>
            new() { Id = id, TenantId = tenantId, OrganizationId = organizationId, Email = email, InviteToken = $"fixture-{id}", ExpiresAt = expiresAt, IsUsed = isUsed };

        private static long? PendingInviteId(LoadTenantDto tenant)
        {
            var json = JsonSerializer.SerializeToElement(tenant, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return json.GetProperty("pendingInviteId").Deserialize<long?>();
        }
    }
}
