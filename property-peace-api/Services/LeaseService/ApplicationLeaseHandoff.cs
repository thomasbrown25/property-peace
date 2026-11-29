using Azure;
using Azure.Storage.Blobs.Models;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Services.ActivationFunnel;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.LeaseService;

public partial class LeaseService
{
    private static bool TryAddApplicantSigner(
        ApplicationLeaseSignerDto applicant, string landlordEmail, List<TenantSignerDto> tenantSigners)
    {
        if (string.Equals(landlordEmail.Trim(), applicant.Email, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!tenantSigners.Any(signer => string.Equals(signer.Email, applicant.Email, StringComparison.OrdinalIgnoreCase)))
        {
            tenantSigners.Add(new TenantSignerDto
            {
                TenantId = -applicant.ApplicationId,
                Name = applicant.Name,
                Email = applicant.Email,
                SigningOrder = tenantSigners.Count + 2
            });
        }
        return true;
    }

    public async Task<ServiceResponse<LoadLeaseDto>> RecordSignedApplicationLeaseAsync(
        long leaseId, long documentId, CancellationToken cancellationToken)
    {
        var organizationId = GetOrganizationIdFromContext();
        if (!organizationId.HasValue)
            return ServiceResponse<LoadLeaseDto>.CreateError("Lease not found", statusCode: 404);
        if (!await HasOrganizationPermissionAsync(organizationId.Value, tenantPermission: false, cancellationToken))
            return ServiceResponse<LoadLeaseDto>.CreateError("Lease management permission is required.", statusCode: 403);
        if (documentId <= 0)
            return ServiceResponse<LoadLeaseDto>.CreateError("Choose the signed lease agreement PDF.", statusCode: 400);
        if (_dataContext == null || _blobServiceClient == null)
            return ServiceResponse<LoadLeaseDto>.CreateError("Document storage is unavailable.", statusCode: 503);

        try
        {
            var lease = await _leaseRepository.GetLeaseById(leaseId, organizationId.Value, cancellationToken);
            if (lease == null)
                return ServiceResponse<LoadLeaseDto>.CreateError("Lease not found", statusCode: 404);

            var signedBlobName = $"organizations/{organizationId}/leases/{leaseId}/recorded/{documentId}/signed.pdf";
            if (lease.LeaseAgreement?.SignatureStatus == ESignatureStatus.Completed)
                return lease.LeaseAgreement.SignedDocumentBlobName == signedBlobName
                    ? ServiceResponse<LoadLeaseDto>.CreateSuccess(lease)
                    : ServiceResponse<LoadLeaseDto>.CreateError("This lease is already recorded as signed.", statusCode: 409);

            if (lease.ApplicationSigner == null ||
                lease.LeaseAgreement?.DocuSignEnvelopeId != null && lease.LeaseAgreement.SignatureStatus is not
                    (ESignatureStatus.Cancelled or ESignatureStatus.Declined or ESignatureStatus.Expired))
            {
                return ServiceResponse<LoadLeaseDto>.CreateError(
                    "A linked approved application and no pending e-signature request are required.", statusCode: 409);
            }

            var document = await _dataContext.TenantDocuments.AsNoTracking().SingleOrDefaultAsync(candidate =>
                candidate.Id == documentId && candidate.LeaseId == leaseId &&
                candidate.OrganizationId == organizationId && candidate.TenantId == null &&
                !candidate.IsDeleted && candidate.DocumentType == ETenantDocumentType.LeaseAgreement,
                cancellationToken);
            if (document == null || string.IsNullOrEmpty(document.BlobName) ||
                !string.Equals(Path.GetExtension(document.FileName), ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResponse<LoadLeaseDto>.CreateError(
                    "Choose a lease agreement PDF uploaded to this lease.", statusCode: 400);
            }

            var source = _blobServiceClient.GetBlobContainerClient("tenant-documents").GetBlobClient(document.BlobName);
            await using var stream = await source.OpenReadAsync(cancellationToken: cancellationToken);
            var container = _blobServiceClient.GetBlobContainerClient(SignedDocumentsContainerName);
            await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
            var signedBlob = container.GetBlobClient(signedBlobName);
            await signedBlob.UploadAsync(stream, new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/pdf" }
            }, cancellationToken);

            var recordedAt = DateTime.UtcNow;
            if (!await _leaseRepository.RecordSignedApplicationLeaseAsync(
                leaseId, organizationId.Value, documentId, document.BlobName, signedBlobName,
                signedBlob.Uri.ToString(), recordedAt, cancellationToken))
            {
                return ServiceResponse<LoadLeaseDto>.CreateError(
                    "The lease changed. Refresh its details and try again.", statusCode: 409);
            }

            if (_activationRecorder != null)
            {
                await _activationRecorder.RecordAsync(new ActivationOccurrenceRequest(
                    organizationId.Value, ActivationMilestones.LeaseSigned, $"lease:{leaseId}",
                    new DateTimeOffset(recordedAt), IsTimestampEstimated: true,
                    SourceEventType: "recorded-signed-lease", SourceEventId: $"lease-document:{documentId}",
                    ActorUserId: _httpContextAccessor.HttpContext?.Items["UserId"] as long?), cancellationToken);
            }

            var updated = await _leaseRepository.GetLeaseById(leaseId, organizationId.Value, cancellationToken);
            return updated == null
                ? ServiceResponse<LoadLeaseDto>.CreateError("Lease not found", statusCode: 404)
                : ServiceResponse<LoadLeaseDto>.CreateSuccess(updated);
        }
        catch (InvalidOperationException ex)
        {
            return ServiceResponse<LoadLeaseDto>.CreateError(ex.Message, statusCode: 409);
        }
        catch (RequestFailedException ex)
        {
            _logger.LogWarning("Could not read or record the signed lease agreement for lease {LeaseId}. Storage returned {Status}.",
                leaseId, ex.Status);
            return ServiceResponse<LoadLeaseDto>.CreateError(
                "The signed lease PDF could not be saved. Try again.", statusCode: 503);
        }
    }
}
