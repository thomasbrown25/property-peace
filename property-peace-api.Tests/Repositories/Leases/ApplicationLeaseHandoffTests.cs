using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.Leases;
using brownstone_hub_api.Tests.Helpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace brownstone_hub_api.Tests.Repositories.Leases;

public sealed class ApplicationLeaseHandoffTests
{
    private const string EnvelopeId = "applicant-signed-envelope";
    private const string ApplicantEmail = "applicant@example.test";
    private static readonly DateTime SignedAt = new(2026, 8, 6, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Lease_creation_links_property_level_application_without_creating_a_tenant()
    {
        await using var db = DbContextFactory.Create();
        await SeedApplicationAsync(db, unitId: null);
        var repository = CreateRepository(db);
        var request = NewLease(isDrafted: true);

        var lease = await repository.AddLease(request, 10);
        db.ChangeTracker.Clear();

        (await db.RentalApplications.SingleAsync()).Should().Match<RentalApplication>(application =>
            application.ConvertedToLeaseId == lease.Id && application.UnitId == 20 &&
            application.Status == EApplicationStatus.Approved);
        (await db.Tenants.ToListAsync()).Should().BeEmpty();
        (await repository.GetLeaseById(lease.Id, 10)).ApplicationSigner.Should().Be(
            new ApplicationLeaseSignerDto(30, "Jo Applicant", ApplicantEmail));
        (await repository.GetLeaseById(lease.Id, 11, default)).Should().BeNull();
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddLease(request, 10));

        await repository.DeleteLease(lease.Id, 10);
        (await db.RentalApplications.SingleAsync()).ConvertedToLeaseId.Should().BeNull();
    }

    [Fact]
    public async Task Completed_envelope_requires_applicant_evidence_and_reuses_the_correct_organization_tenant()
    {
        await using var db = DbContextFactory.Create();
        await SeedApplicationAsync(db, unitId: 20);
        var repository = CreateRepository(db);
        var lease = await repository.AddLease(NewLease(isDrafted: false), 10);
        db.Tenants.AddRange(
            new Tenant { Id = 40, OrganizationId = 10, Email = ApplicantEmail.ToUpperInvariant(), Firstname = "Jo", Lastname = "Applicant" },
            new Tenant { Id = 41, OrganizationId = 11, Email = ApplicantEmail, Firstname = "Other", Lastname = "Tenant" });
        await db.SaveChangesAsync();
        (await repository.PersistSentEnvelopeAsync(lease.Id, 10, EnvelopeId, SignedAt.AddDays(-1), null, default))
            .Should().Be(EnvelopeId);
        var mapping = (await repository.GetLeaseByDocuSignEnvelopeIdAsync(EnvelopeId, default))!;

        await repository.ApplyDocuSignConnectUpdateAsync(mapping,
            new(EnvelopeId, ESignatureStatus.Completed, SignedAt, new Dictionary<string, DateTime> { ["owner@example.test"] = SignedAt }),
            default);
        (await db.TenantLeases.ToListAsync()).Should().BeEmpty();
        (await db.RentalApplications.SingleAsync()).Status.Should().Be(EApplicationStatus.Approved);

        var recipients = new Dictionary<string, DateTime> { [ApplicantEmail] = SignedAt.AddMinutes(-1) };
        var update = new DocuSignConnectUpdate(EnvelopeId, ESignatureStatus.Completed, SignedAt, recipients);
        (await repository.ApplyDocuSignConnectUpdateAsync(mapping, update, default)).Applied.Should().BeTrue();
        (await repository.ApplyDocuSignConnectUpdateAsync(mapping, update, default)).Applied.Should().BeFalse();
        (await db.Tenants.CountAsync()).Should().Be(2);
        (await db.TenantLeases.SingleAsync()).Should().Match<TenantLease>(link =>
            link.LeaseId == lease.Id && link.TenantId == 40 && link.TenantSignedAt == SignedAt.AddMinutes(-1));
        (await db.RentalApplications.SingleAsync()).Should().Match<RentalApplication>(application =>
            application.ConvertedToTenantId == 40 && application.Status == EApplicationStatus.LeaseSigned);
    }

    [Fact]
    public async Task Recording_signed_pdf_finalizes_draft_and_promotes_once()
    {
        await using var db = DbContextFactory.Create();
        await SeedApplicationAsync(db, unitId: 20);
        var repository = CreateRepository(db);
        var lease = await repository.AddLease(NewLease(isDrafted: true), 10);
        db.TenantDocuments.Add(new TenantDocument
        {
            Id = 50, OrganizationId = 10, LeaseId = lease.Id, FileName = "signed.pdf",
            BlobName = "upload.pdf", DocumentType = ETenantDocumentType.LeaseAgreement
        });
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.RecordSignedApplicationLeaseAsync(
            lease.Id, 10, 50, "wrong-upload.pdf", "signed.pdf", "https://example.test/signed.pdf", SignedAt, default));
        (await db.Tenants.ToListAsync()).Should().BeEmpty();
        for (var attempt = 0; attempt < 2; attempt++)
            (await repository.RecordSignedApplicationLeaseAsync(
                lease.Id, 10, 50, "upload.pdf", "signed.pdf", "https://example.test/signed.pdf", SignedAt, default)).Should().BeTrue();
        var completed = await repository.GetLeaseById(lease.Id, 10);
        completed.IsActive.Should().BeTrue();
        completed.ApplicationSigner.Should().BeNull();
        completed.LeaseAgreement!.SignatureStatus.Should().Be(ESignatureStatus.Completed);
        completed.Tenants.Should().ContainSingle(tenant => tenant.Email == ApplicantEmail);
    }

    [Fact]
    public async Task Reusing_an_existing_tenant_for_a_future_lease_preserves_their_current_unit()
    {
        await using var db = DbContextFactory.Create();
        await SeedApplicationAsync(db, unitId: 20);
        db.Units.Add(new Unit { Id = 21, OrganizationId = 10, PropertyId = 15, Name = "B" });
        db.Leases.Add(new Lease
        {
            Id = 31, OrganizationId = 10, UnitId = 21,
            StartDate = DateTime.Today.AddMonths(-1), EndDate = DateTime.Today.AddMonths(1)
        });
        db.Tenants.Add(new Tenant
        {
            Id = 40, OrganizationId = 10, UnitId = 21, Email = ApplicantEmail,
            Firstname = "Jo", Lastname = "Applicant"
        });
        db.TenantLeases.Add(new TenantLease { LeaseId = 31, TenantId = 40 });
        await db.SaveChangesAsync();
        var repository = CreateRepository(db);
        var request = NewLease(isDrafted: false);
        request.StartDate = DateTime.Today.AddMonths(2);
        request.EndDate = DateTime.Today.AddMonths(14);
        var lease = await repository.AddLease(request, 10);
        await repository.PersistSentEnvelopeAsync(lease.Id, 10, EnvelopeId, SignedAt, null, default);
        var update = new SignatureSyncUpdate(EnvelopeId, ESignatureStatus.Completed, SignedAt, null,
            null, null, null, null, new Dictionary<string, DateTime> { [ApplicantEmail] = SignedAt });
        await repository.ApplySignatureSyncAsync(lease.Id, 10, update, default);
        db.ChangeTracker.Clear();

        (await db.Tenants.SingleAsync()).UnitId.Should().Be(21);
        (await db.TenantLeases.CountAsync()).Should().Be(2);
        (await repository.GetLeaseById(31, 10)).Tenants.Should().ContainSingle().Which.Id.Should().Be(40);
        (await repository.GetLeaseById(lease.Id, 10)).Tenants.Should().ContainSingle().Which.LeaseId.Should().Be(lease.Id);
    }

    private static LeaseRepository CreateRepository(DataContext db) =>
        new(db, NullLogger<LeaseRepository>.Instance, MapperFactory.Create());

    private static UpdateLeaseDto NewLease(bool isDrafted) => new()
    {
        ApplicationId = 30, PropertyId = 15, UnitId = 20, IsDrafted = isDrafted,
        StartDate = new DateTime(2026, 9, 1), EndDate = new DateTime(2027, 8, 31),
        RentAmount = 1000m, LeaseLength = 12, RentFrequency = "Monthly", RentDueDay = 1
    };

    private static async Task SeedApplicationAsync(DataContext db, long? unitId)
    {
        db.Organizations.Add(new Organization { Id = 10, Name = "Test", IsActive = true });
        db.Properties.Add(new Property { Id = 15, OrganizationId = 10, Name = "Rental", LandlordId = 99 });
        db.Units.Add(new Unit { Id = 20, OrganizationId = 10, PropertyId = 15, Name = "A" });
        db.RentalApplications.Add(new RentalApplication
        {
            Id = 30, OrganizationId = 10, PropertyId = 15, UnitId = unitId, LandlordId = 99,
            Status = EApplicationStatus.Approved, FirstName = "Jo", LastName = "Applicant", Email = ApplicantEmail
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }
}
