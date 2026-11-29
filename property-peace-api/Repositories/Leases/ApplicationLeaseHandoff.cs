using System.Data;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Tenant;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Utils;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Repositories.Leases;

public partial class LeaseRepository
{
    private async Task<RentalApplication?> GetApplicationForLeaseCreationAsync(
        UpdateLeaseDto request, Unit unit, long? organizationId)
    {
        if (request.ApplicationId is not long applicationId) return null;

        var application = await _context.RentalApplications
            .Include(candidate => candidate.ConvertedToLease)
            .SingleOrDefaultAsync(candidate =>
                candidate.Id == applicationId && candidate.OrganizationId == organizationId &&
                candidate.PropertyId == unit.PropertyId && (candidate.UnitId == null || candidate.UnitId == unit.Id));

        if (application == null || application.Status != EApplicationStatus.Approved ||
            application.ConvertedToTenantId.HasValue || string.IsNullOrWhiteSpace(application.Email) ||
            string.IsNullOrWhiteSpace($"{application.FirstName} {application.LastName}") ||
            application.ConvertedToLease is { IsDeleted: false })
        {
            throw new InvalidOperationException(
                "Choose an approved application with contact information for this unit that is not linked to another lease.");
        }

        return application;
    }

    private IQueryable<RentalApplication> ApplicationsForLease(long leaseId, long organizationId) =>
        _context.RentalApplications.Where(application =>
            application.ConvertedToLeaseId == leaseId && application.OrganizationId == organizationId &&
            application.PropertyId == application.ConvertedToLease!.Unit.PropertyId &&
            application.UnitId == application.ConvertedToLease.UnitId);

    private IQueryable<RentalApplication> ApprovedApplicationForLease(long leaseId, long organizationId) =>
        ApplicationsForLease(leaseId, organizationId).Where(application =>
            application.Status == EApplicationStatus.Approved && !application.ConvertedToTenantId.HasValue);

    private static ApplicationLeaseSignerDto ToApplicationSigner(RentalApplication application) =>
        new(application.Id, $"{application.FirstName} {application.LastName}".Trim(), application.Email.Trim());

    private async Task<LoadLeaseDto?> MapWithApplicationSignerAsync(
        Lease? lease, long organizationId, CancellationToken cancellationToken)
    {
        if (lease == null) return null;

        var result = _mapper.Map<LoadLeaseDto>(lease);
        if (result == null) return null;
        var application = await ApplicationsForLease(lease.Id, organizationId).AsNoTracking()
            .Where(application => application.Status == EApplicationStatus.Approved ||
                application.Status == EApplicationStatus.LeaseSigned)
            .Select(application => new
            {
                application.Id, application.FirstName, application.LastName, application.Email,
                application.Status, application.ConvertedToTenantId
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (application is { Status: EApplicationStatus.Approved, ConvertedToTenantId: null })
            result.ApplicationSigner = new(application.Id, $"{application.FirstName} {application.LastName}".Trim(), application.Email.Trim());
        if (application is { Status: EApplicationStatus.LeaseSigned, ConvertedToTenantId: long tenantId } &&
            !result.Tenants.Any(tenant => tenant.Id == tenantId))
        {
            // A tenant can sign a future lease while their current mailing/unit attribution
            // belongs to an incumbent lease. The explicit lease link is still valid.
            var linkedTenant = lease.TenantLeases.SingleOrDefault(link => link.TenantId == tenantId &&
                link.Tenant is { IsDeleted: false } && link.Tenant.OrganizationId == organizationId)?.Tenant;
            if (linkedTenant != null)
            {
                var tenant = _mapper.Map<LoadTenantDto>(linkedTenant);
                tenant.LeaseId = lease.Id;
                result.Tenants.Add(tenant);
            }
        }
        return result;
    }

    private async Task PromoteSignedApplicantAsync(
        LeaseAgreement agreement, long organizationId, DateTime completedAt,
        IReadOnlyDictionary<string, DateTime>? signedRecipients, CancellationToken cancellationToken)
    {
        if (signedRecipients is { Count: 0 }) return;

        var application = await ApprovedApplicationForLease(agreement.LeaseId, organizationId)
            .SingleOrDefaultAsync(cancellationToken);
        if (application == null) return;

        var email = application.Email.Trim();
        DateTime? applicantSignedAt = null;
        if (signedRecipients != null)
        {
            var signedByApplicant = signedRecipients.FirstOrDefault(pair =>
                string.Equals(pair.Key.Trim(), email, StringComparison.OrdinalIgnoreCase));
            // A completed envelope may contain only a landlord signature in the legacy flow.
            // Require the linked applicant's authoritative recipient evidence for promotion.
            if (string.IsNullOrEmpty(signedByApplicant.Key)) return;
            applicantSignedAt = signedByApplicant.Value;
        }

        var unit = await _context.Units.Include(candidate => candidate.Property)
            .SingleAsync(candidate => candidate.Id == application.UnitId &&
                candidate.Property.OrganizationId == organizationId, cancellationToken);
        if (unit.RentalMode != ERentalMode.LongTerm)
            throw new InvalidOperationException("The linked application is no longer for a long-term unit.");

        var normalizedEmail = email.ToUpperInvariant();
        var matchingTenants = await _context.Tenants
            .Where(tenant => tenant.OrganizationId == organizationId && !tenant.IsDeleted &&
                tenant.Email != null && tenant.Email.Trim().ToUpper() == normalizedEmail)
            .Take(2).ToListAsync(cancellationToken);
        if (matchingTenants.Count > 1)
            throw new InvalidOperationException("Multiple tenants have the applicant’s email. Resolve the duplicate tenant records and try again.");

        var tenant = matchingTenants.SingleOrDefault();
        if (tenant == null)
        {
            tenant = new Tenant
            {
                OrganizationId = organizationId,
                Firstname = application.FirstName,
                Lastname = application.LastName,
                Email = email,
                PhoneNumber = application.PhoneNumber,
                CreatedAt = completedAt
            };
            _context.Tenants.Add(tenant);
        }
        var today = DateTime.Today;
        var hasCurrentLeaseElsewhere = tenant.Id > 0 && tenant.UnitId.HasValue && tenant.UnitId != unit.Id &&
            await _context.Leases.Where(LeaseOccupancy.ActiveOn(today)).AnyAsync(lease =>
                lease.OrganizationId == organizationId && lease.UnitId == tenant.UnitId &&
                lease.TenantLeases.Any(link => link.TenantId == tenant.Id), cancellationToken);
        if (!hasCurrentLeaseElsewhere)
            tenant.UnitId = unit.Id;

        var link = tenant.Id > 0
            ? await _context.TenantLeases.SingleOrDefaultAsync(candidate =>
                candidate.LeaseId == agreement.LeaseId && candidate.TenantId == tenant.Id, cancellationToken)
            : null;
        if (link == null)
        {
            link = new TenantLease { LeaseId = agreement.LeaseId, Tenant = tenant, CreatedAt = completedAt };
            _context.TenantLeases.Add(link);
        }
        if (applicantSignedAt.HasValue)
            link.TenantSignedAt ??= applicantSignedAt;
        application.ConvertedToTenant = tenant;
        application.Status = EApplicationStatus.LeaseSigned;
        application.UpdatedAt = completedAt;

        var lease = await _context.Leases.AsNoTracking().Where(candidate => candidate.Id == agreement.LeaseId)
            .Select(candidate => new { candidate.StartDate, candidate.EndDate })
            .SingleAsync(cancellationToken);
        if (lease.StartDate?.Date <= today && (!lease.EndDate.HasValue || lease.EndDate.Value.Date >= today))
        {
            unit.IsOccupied = true;
            unit.Property.IsOccupied = true;
        }
    }

    public async Task<bool> RecordSignedApplicationLeaseAsync(
        long leaseId, long organizationId, long documentId, string sourceBlobName,
        string signedBlobName, string signedBlobUrl, DateTime recordedAt, CancellationToken cancellationToken)
    {
        await using var transaction = _context.Database.IsRelational()
            ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;

        var unitId = await _context.Leases.AsNoTracking().Where(candidate => candidate.Id == leaseId &&
                !candidate.IsDeleted && candidate.OrganizationId == organizationId &&
                candidate.Unit.Property.OrganizationId == organizationId)
            .Select(candidate => (long?)candidate.UnitId).SingleOrDefaultAsync(cancellationToken);
        if (unitId == null) return false;
        if (_context.Database.IsSqlServer())
            await _context.Database.SqlQueryRaw<long>(
                "SELECT Id AS Value FROM [property].[Units] WITH (UPDLOCK, HOLDLOCK) WHERE Id = {0}", unitId.Value)
                .SingleAsync(cancellationToken);

        var lease = await _context.Leases.Include(candidate => candidate.LeaseAgreement)
            .SingleOrDefaultAsync(candidate => candidate.Id == leaseId && !candidate.IsDeleted &&
                candidate.OrganizationId == organizationId && candidate.Unit.Property.OrganizationId == organizationId,
                cancellationToken);
        if (lease == null) return false;

        var agreement = lease.LeaseAgreement;
        if (agreement?.SignatureStatus == ESignatureStatus.Completed)
        {
            // The same uploaded PDF can be acknowledged again after a successful write.
            return agreement.DocuSignEnvelopeId == null && agreement.SignedDocumentBlobName == signedBlobName;
        }
        if (agreement?.DocuSignEnvelopeId != null && agreement.SignatureStatus is not
                (ESignatureStatus.Cancelled or ESignatureStatus.Declined or ESignatureStatus.Expired) ||
            (!lease.IsActive && agreement?.IsDrafted != true) ||
            !await ApprovedApplicationForLease(leaseId, organizationId).AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException("Recording a signed agreement requires a linked approved application and no pending e-signature request.");
        }
        if (!await _context.TenantDocuments.AnyAsync(document => document.Id == documentId &&
                document.LeaseId == leaseId && document.OrganizationId == organizationId &&
                document.TenantId == null && !document.IsDeleted &&
                document.DocumentType == ETenantDocumentType.LeaseAgreement && document.BlobName == sourceBlobName,
                cancellationToken))
        {
            throw new InvalidOperationException("The selected PDF is no longer available on this lease.");
        }

        if (agreement?.IsDrafted == true)
        {
            if (!lease.RentAmount.HasValue || !lease.LeaseLength.HasValue ||
                string.IsNullOrWhiteSpace(lease.RentFrequency) || !lease.RentDueDay.HasValue)
                throw new InvalidOperationException("Enter the complete lease terms before recording the signed agreement.");
            await ValidateTermAsync(lease.UnitId, lease.Id, lease.StartDate, lease.EndDate);
            agreement.IsDrafted = false;
            lease.IsActive = true;
        }
        if (agreement == null)
        {
            agreement = new LeaseAgreement { LeaseId = leaseId, IsDrafted = false };
            _context.LeaseAgreements.Add(agreement);
        }
        agreement.SignatureStatus = ESignatureStatus.Completed;
        agreement.DocuSignEnvelopeId = null;
        agreement.SignatureCompletedAt = recordedAt;
        agreement.SignedDocumentBlobName = signedBlobName;
        agreement.SignedDocumentBlobUrl = signedBlobUrl;
        await PromoteSignedApplicantAsync(agreement, organizationId, recordedAt, null, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
