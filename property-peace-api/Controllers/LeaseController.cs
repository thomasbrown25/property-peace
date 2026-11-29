using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.LeaseAgreement;
using brownstone_hub_api.Models;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Services.LeaseService;
using brownstone_hub_api.Services.ESignatureService;
using brownstone_hub_api.Config;
using brownstone_hub_api.Filters;
using brownstone_hub_api.Services.TenantDocumentService;
using brownstone_hub_api.Services.UserService;
using brownstone_hub_api.Services.AzureBlobService;
using brownstone_hub_api.Services.NotificationService;
using brownstone_hub_api.Dtos.Notification;
using brownstone_hub_api.Repositories.Tenants;
using brownstone_hub_api.Helpers;
using brownstone_hub_api.Data;
using brownstone_hub_api.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace brownstone_hub_api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class LeaseController(
        ILeaseService leaseService,
        IESignatureService eSignatureService,
        ITenantDocumentService tenantDocumentService,
        BlobServiceClient blobServiceClient,
        IUserService userService,
        ITenantRepository tenantRepository,
        DataContext dataContext,
        IAzureBlobService azureBlobService,
        INotificationService notificationService,
        ILogger<LeaseController> logger,
        IConfiguration configuration) : ControllerBase
    {
        private readonly ILeaseService _leaseService = leaseService;
        private readonly IESignatureService _eSignatureService = eSignatureService;
        private readonly ITenantDocumentService _tenantDocumentService = tenantDocumentService;
        private readonly BlobServiceClient _blobServiceClient = blobServiceClient;
        private readonly IUserService _userService = userService;
        private readonly ITenantRepository _tenantRepository = tenantRepository;
        private readonly DataContext _dataContext = dataContext;
        private readonly IAzureBlobService _azureBlobService = azureBlobService;
        private readonly INotificationService _notificationService = notificationService;
        private readonly ILogger<LeaseController> _logger = logger;
        private readonly IConfiguration _configuration = configuration;
        private const string SignedDocumentsContainerName = "signed-documents";

        private async Task<bool> RequireLeaseManagementPermissionAsync(CancellationToken cancellationToken)
        {
            var organizationId = this.GetCurrentOrganizationIdOrForbid();
            var userId = HttpContext.Items.TryGetValue("UserId", out var userIdObject) && userIdObject is long id ? id : 0;
            return userId > 0 && await _dataContext.OrganizationMembers.AsNoTracking().AnyAsync(member =>
                member.UserId == userId && member.OrganizationId == organizationId && member.IsActive
                && (member.Role == "Owner" || member.Role == "Admin"
                    || member.Role == "Manager" && member.CanManageLeases), cancellationToken);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost]
        public async Task<IActionResult> AddOrUpdateLease(UpdateLeaseDto lease)
        {
            var response = await _leaseService.AddOrUpdateLease(lease);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId}/notify-tenant/{tenantId}")]
        public async Task<IActionResult> NotifyTenantLeaseAdded(long leaseId, long tenantId)
        {
            try
            {
                var organizationId = this.GetCurrentOrganizationIdOrForbid();
                await _leaseService.SendLeaseAddedNotificationAsync(leaseId, tenantId, organizationId);
                return Ok(new { success = true, message = "Notification sent successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending lease added notification for lease {LeaseId} to tenant {TenantId}", leaseId, tenantId);
                return StatusCode(500, new { success = false, message = "Failed to send notification" });
            }
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpDelete("{leaseId}/tenants/{tenantId}")]
        public async Task<IActionResult> RemoveTenantFromLease(long leaseId, long tenantId)
        {
            var response = await _leaseService.RemoveTenantFromLease(leaseId, tenantId);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        /// <summary>Reloads persisted builder progress even before a document has been generated.</summary>
        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("{leaseId}/agreement")]
        public async Task<IActionResult> GetLeaseAgreementProgress(long leaseId)
        {
            var organizationId = this.GetCurrentOrganizationIdOrForbid();
            var userId = HttpContext.Items.TryGetValue("UserId", out var userIdObject) && userIdObject is long id ? id : 0;
            var canManageLeases = userId > 0 && await _dataContext.OrganizationMembers.AsNoTracking().AnyAsync(member =>
                member.UserId == userId && member.OrganizationId == organizationId && member.IsActive
                && (member.Role == "Owner" || member.Role == "Admin"
                    || member.Role == "Manager" && member.CanManageLeases));
            if (!canManageLeases) return Forbid();

            var lease = await _dataContext.Leases.AsNoTracking().Include(l => l.LeaseAgreement)
                .FirstOrDefaultAsync(l => l.Id == leaseId && !l.IsDeleted
                    && l.Unit.Property.OrganizationId == organizationId
                    && (!l.OrganizationId.HasValue || l.OrganizationId == organizationId));
            if (lease?.LeaseAgreement == null)
                return NotFound(new { Message = "Lease agreement has not been started." });

            var isFinalized = await _dataContext.LeaseInstances.AsNoTracking()
                .AnyAsync(i => i.LeaseId == leaseId && i.IsFinalized);
            return Ok(new { success = true, data = LeaseAgreementProgressDto.From(lease.LeaseAgreement, isFinalized) });
        }

        /// <summary>Saves supplemental agreement data and durable builder progress atomically. Step flags are append-only.</summary>
        [Authorize(Roles = "Landlord,Admin")]
        [HttpPatch("{leaseId}/agreement")]
        public async Task<IActionResult> UpdateLeaseAgreement(long leaseId, [FromBody] UpdateLeaseAgreementDto dto)
        {
            var organizationId = this.GetCurrentOrganizationIdOrForbid();
            var userId = HttpContext.Items.TryGetValue("UserId", out var userIdObject) && userIdObject is long id ? id : 0;
            var canManageLeases = userId > 0 && await _dataContext.OrganizationMembers.AsNoTracking().AnyAsync(member =>
                member.UserId == userId && member.OrganizationId == organizationId && member.IsActive
                && (member.Role == "Owner" || member.Role == "Admin"
                    || member.Role == "Manager" && member.CanManageLeases));
            if (!canManageLeases) return Forbid();

            // Start an agreement only for a real, saved lease. Never accept a second copy of
            // location, terms, financials, or non-landlord people through the agreement endpoint.
            var lease = await _dataContext.Leases.Include(l => l.LeaseAgreement)
                .FirstOrDefaultAsync(l => l.Id == leaseId && !l.IsDeleted
                    && l.Unit.Property.OrganizationId == organizationId
                    && (!l.OrganizationId.HasValue || l.OrganizationId == organizationId));
            if (lease == null)
                return NotFound(new { Message = "Lease not found" });

            var agreement = lease.LeaseAgreement;
            if (agreement?.LandlordSignedAt != null || agreement?.SignatureCompletedAt != null
                || !string.IsNullOrEmpty(agreement?.DocuSignEnvelopeId)
                || agreement?.SignatureStatus == ESignatureStatus.Completed
                || await _dataContext.LeaseInstances.AnyAsync(i => i.LeaseId == leaseId && i.IsFinalized))
                return Conflict(new { Message = "A finalized or signed agreement cannot be edited." });

            if (agreement == null)
            {
                agreement = new LeaseAgreement { LeaseId = lease.Id, IsDrafted = false };
                _dataContext.LeaseAgreements.Add(agreement);
                lease.LeaseAgreement = agreement;
            }
            await brownstone_hub_api.Repositories.Leases.LeaseAgreementWriter.ApplyAsync(_dataContext, lease, dto);

            if (dto.IsLeaseSpecificsComplete == true)        agreement.IsLeaseSpecificsComplete = true;
            if (dto.IsRentDepositFeesComplete == true)       agreement.IsRentDepositFeesComplete = true;
            if (dto.IsPeopleOnLeaseComplete == true)         agreement.IsPeopleOnLeaseComplete = true;
            if (dto.IsPetsSmokingOtherComplete == true)      agreement.IsPetsSmokingOtherComplete = true;
            if (dto.IsUtilitiesMaintenanceKeysComplete == true) agreement.IsUtilitiesMaintenanceKeysComplete = true;
            if (dto.IsProvisionsAttachmentsComplete == true) agreement.IsProvisionsAttachmentsComplete = true;

            await _dataContext.SaveChangesAsync();
            return Ok(new { success = true, data = LeaseAgreementProgressDto.From(agreement, isFinalized: false) });
        }

        /// <summary>Marks the lease as no longer a draft (IsDrafted = false). Call when user completes all "Finish Setting Up" steps on the lease page.</summary>
        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId}/complete-draft")]
        public async Task<IActionResult> CompleteDraft(long leaseId)
        {
            var response = await _leaseService.CompleteDraft(leaseId);
            if (!response.Success)
                return StatusCode(response.StatusCode, new { response.Message, response.Errors });
            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId:long}/record-signed-agreement")]
        public async Task<IActionResult> RecordSignedAgreement(
            long leaseId, [FromBody] RecordSignedAgreementDto request, CancellationToken cancellationToken)
        {
            var response = await _leaseService.RecordSignedApplicationLeaseAsync(
                leaseId, request.DocumentId, cancellationToken);
            return response.Success
                ? Ok(response)
                : StatusCode(response.StatusCode, new { response.Message, response.Errors });
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId}/tenants/{tenantId}")]
        public async Task<IActionResult> AddTenantToLease(long leaseId, long tenantId)
        {
            var response = await _leaseService.AddTenantToLease(leaseId, tenantId);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Tenant,Admin")]
        [HttpGet("tenant/my-leases")]
        [TenantSelfOrganization(allowWithoutOrganization: true)]
        public async Task<IActionResult> GetMyLeases()
        {
            // Get current user ID from JWT token (try multiple claim names)
            long? userId = null;
            var userIdClaim = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim))
            {
                userIdClaim = User?.FindFirst("userId")?.Value;
            }
            
            // If user ID not found in claims, try to parse if it's a number
            if (!string.IsNullOrEmpty(userIdClaim) && long.TryParse(userIdClaim, out var parsedUserId))
            {
                userId = parsedUserId;
            }
            else
            {
                // If user ID not in claims, look up by email (from "sub" claim or NameIdentifier)
                var email = User?.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(email))
                {
                    email = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                }
                if (string.IsNullOrEmpty(email))
                {
                    email = User?.FindFirst(ClaimTypes.Name)?.Value;
                }

                if (!string.IsNullOrEmpty(email))
                {
                    try
                    {
                        var userResponse = await _userService.GetUserByEmailAsync(email);
                        if (userResponse.Success && userResponse.Data != null)
                        {
                            userId = userResponse.Data.Id;
                        }
                    }
                    catch (Exception)
                    {
                        return Unauthorized(new { Message = "Unable to retrieve user information" });
                    }
                }
            }

            if (!userId.HasValue)
            {
                return Unauthorized(new { Message = "User ID not found in token" });
            }

            var response = await _leaseService.GetLeasesByTenantUserId(userId.Value);
            if (response.Success && response.Data != null && HttpContext.Items.TryGetValue("OrganizationId", out var scope) && scope is long organizationId)
                response.Data = response.Data.Where(lease => lease.OrganizationId == organizationId).ToList();

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Tenant,Admin")]
        [HttpGet("tenant/my-lease")]
        [TenantSelfOrganization(allowWithoutOrganization: true)]
        public async Task<IActionResult> GetMyLease()
        {
            long? userId = null;
            var userIdClaim = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim))
                userIdClaim = User?.FindFirst("userId")?.Value;

            if (!string.IsNullOrEmpty(userIdClaim) && long.TryParse(userIdClaim, out var parsedUserId))
            {
                userId = parsedUserId;
            }
            else
            {
                var email = User?.FindFirst("sub")?.Value
                    ?? User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? User?.FindFirst(ClaimTypes.Name)?.Value;

                if (!string.IsNullOrEmpty(email))
                {
                    var userResponse = await _userService.GetUserByEmailAsync(email);
                    if (userResponse.Success && userResponse.Data != null)
                        userId = userResponse.Data.Id;
                }
            }

            if (!userId.HasValue)
                return Unauthorized(new { Message = "User ID not found in token" });

            var leasesResponse = await _leaseService.GetLeasesByTenantUserId(userId.Value);
            if (leasesResponse.Success && leasesResponse.Data != null && HttpContext.Items.TryGetValue("OrganizationId", out var scope) && scope is long organizationId)
                leasesResponse.Data = leasesResponse.Data.Where(lease => lease.OrganizationId == organizationId).ToList();
            if (!leasesResponse.Success || leasesResponse.Data == null || !leasesResponse.Data.Any())
                return NotFound(new { Message = "No lease found", Errors = new { Details = "No active lease found for this tenant" } });

            var lease = SelectCurrentTenantLease(leasesResponse.Data, DateTime.UtcNow.Date);
            if (lease == null)
                return NotFound(new { Message = "No current lease found", Errors = new { Details = "No current lease found for this tenant" } });

            return Ok(ServiceResponse<LoadLeaseDto>.CreateSuccess(lease));
        }

        public static LoadLeaseDto? SelectCurrentTenantLease(IEnumerable<LoadLeaseDto> leases, DateTime date)
        {
            var today = date.Date;
            return leases.Where(l => l.IsActive && l.StartDate.HasValue && l.StartDate.Value.Date <= today &&
                    (!l.EndDate.HasValue || l.EndDate.Value.Date >= today))
                .OrderBy(l => l.EndDate ?? DateTime.MaxValue)
                .ThenBy(l => l.StartDate)
                .FirstOrDefault();
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("property/{propertyId:long}")]
        public async Task<IActionResult> GetPropertyLeases(long propertyId, CancellationToken cancellationToken)
        {
            var organizationId = this.GetCurrentOrganizationIdOrForbid();
            if (!await RequireLeaseManagementPermissionAsync(cancellationToken)) return Forbid();

            var propertyExists = await _dataContext.Properties.AsNoTracking().AnyAsync(property =>
                property.Id == propertyId && property.OrganizationId == organizationId && !property.IsDeleted,
                cancellationToken);
            if (!propertyExists) return NotFound(new { message = "Property not found" });

            var leases = await _dataContext.Leases.AsNoTracking()
                .Where(lease => lease.Unit.PropertyId == propertyId &&
                    lease.Unit.Property.OrganizationId == organizationId &&
                    lease.OrganizationId == organizationId && !lease.IsDeleted && lease.IsActive)
                .OrderBy(lease => lease.StartDate)
                .Select(lease => new { lease.Id, lease.UnitId, lease.StartDate, lease.EndDate, lease.IsActive })
                .ToListAsync(cancellationToken);
            return Ok(new { success = true, data = leases });
        }

        // Property lease workspace needs both current and historical contracts.
        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("property/{propertyId:long}/all")]
        public async Task<IActionResult> GetAllPropertyLeases(long propertyId, CancellationToken cancellationToken)
        {
            var organizationId = this.GetCurrentOrganizationIdOrForbid();
            if (!await RequireLeaseManagementPermissionAsync(cancellationToken)) return Forbid();

            var propertyExists = await _dataContext.Properties.AsNoTracking().AnyAsync(property =>
                property.Id == propertyId && property.OrganizationId == organizationId && !property.IsDeleted,
                cancellationToken);
            if (!propertyExists) return NotFound(new { message = "Property not found" });

            var leases = await _dataContext.Leases.AsNoTracking()
                .Where(lease => lease.Unit.PropertyId == propertyId &&
                    lease.Unit.Property.OrganizationId == organizationId &&
                    lease.OrganizationId == organizationId && !lease.IsDeleted && !lease.Unit.Property.IsDeleted)
                .OrderByDescending(lease => lease.StartDate)
                .ThenByDescending(lease => lease.Id)
                .Select(lease => new {
                    lease.Id, lease.UnitId, lease.Name, lease.StartDate, lease.EndDate,
                    lease.RentAmount, lease.IsActive,
                    IsDrafted = lease.LeaseAgreement != null && lease.LeaseAgreement.IsDrafted == true
                })
                .ToListAsync(cancellationToken);
            return Ok(new { success = true, data = leases });
        }

        // Checklist creation needs ended leases too; the existing property endpoint intentionally returns only active ones.
        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("property/{propertyId:long}/checklist-options")]
        public async Task<IActionResult> GetChecklistLeaseOptions(long propertyId, CancellationToken cancellationToken)
        {
            var organizationId = this.GetCurrentOrganizationIdOrForbid();
            if (!await RequireLeaseManagementPermissionAsync(cancellationToken)) return Forbid();
            var propertyExists = await _dataContext.Properties.AsNoTracking().AnyAsync(property =>
                property.Id == propertyId && property.OrganizationId == organizationId && !property.IsDeleted,
                cancellationToken);
            if (!propertyExists) return NotFound(new { message = "Property not found" });

            var leases = await _dataContext.Leases.AsNoTracking()
                .Where(lease => lease.Unit.PropertyId == propertyId &&
                    lease.Unit.Property.OrganizationId == organizationId &&
                    lease.OrganizationId == organizationId && !lease.IsDeleted && !lease.Unit.Property.IsDeleted)
                .OrderByDescending(lease => lease.StartDate)
                .Select(lease => new {
                    lease.Id, lease.UnitId, lease.StartDate, lease.EndDate, lease.IsActive,
                    IsDrafted = lease.LeaseAgreement != null && lease.LeaseAgreement.IsDrafted == true
                })
                .ToListAsync(cancellationToken);
            return Ok(new { success = true, data = leases });
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("{unitId}")]
        public async Task<IActionResult> GetLease(long unitId)
        {
            var response = await _leaseService.GetLease(unitId);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("by-id/{leaseId:long}")]
        public async Task<IActionResult> GetLeaseById(long leaseId)
        {
            var response = await _leaseService.GetLeaseById(leaseId);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("active/{propertyId}")]
        public async Task<IActionResult> GetActiveLease(long propertyId)
        {
            var response = await _leaseService.GetActiveLease(propertyId);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteLease(long id, [FromQuery] DeleteLeaseOptionsDto options)
        {
            var response = await _leaseService.DeleteLease(id, options);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{id}/end")]
        public async Task<IActionResult> EndLease(long id)
        {
            var response = await _leaseService.EndLease(id);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{id}/reopen")]
        public async Task<IActionResult> ReopenLease(long id)
        {
            var response = await _leaseService.ReopenLease(id);

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("history")]
        public async Task<IActionResult> GetLeaseHistory()
        {
            var response = await _leaseService.GetLeaseHistory();

            if (!response.Success)
                return StatusCode(response.StatusCode, new
                {
                    response.Message,
                    response.Errors
                });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId}/sign-landlord")]
        [RequireFeatureReady(FeatureKeys.ESignature)]
        public async Task<IActionResult> SignLandlordOnly(long leaseId, [FromBody] SendLeaseForSignatureDto request, CancellationToken cancellationToken)
        {
            if (!await RequireLeaseManagementPermissionAsync(cancellationToken)) return Forbid();
            if (leaseId != request.LeaseId)
                return BadRequest(new { Message = "Lease ID mismatch" });

            var frontendBaseUrl = _configuration["FrontendBaseUrl"] ?? 
                (Request.IsHttps ? $"https://{Request.Host}" : $"http://{Request.Host}");
            
            var response = await _leaseService.SignLandlordOnlyAsync(leaseId, request, frontendBaseUrl, cancellationToken);
            
            if (!response.Success)
                return StatusCode(response.StatusCode, new { response.Message, response.Errors });

            return Ok(new { success = true, data = response.Data, message = response.Data?.Message });
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId}/send-for-signature")]
        [RequireFeatureReady(FeatureKeys.ESignature)]
        public async Task<IActionResult> SendLeaseForSignature(long leaseId, [FromBody] SendLeaseForSignatureDto request, CancellationToken cancellationToken)
        {
            if (!await RequireLeaseManagementPermissionAsync(cancellationToken)) return Forbid();
            if (leaseId != request.LeaseId)
                return BadRequest(new { Message = "Lease ID mismatch" });

            // Get current user ID (landlord)
            long? landlordId = null;
            var userIdClaim = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim))
            {
                userIdClaim = User?.FindFirst("userId")?.Value;
            }
            if (!string.IsNullOrEmpty(userIdClaim) && long.TryParse(userIdClaim, out var parsedUserId))
            {
                landlordId = parsedUserId;
            }
            else
            {
                return Unauthorized(new { Message = "Unable to determine user ID" });
            }

            // Get organization ID from context
            var organizationId = this.GetCurrentOrganizationId();

            var response = await _leaseService.SendLeaseForSignatureAsync(leaseId, request, landlordId.Value, organizationId, cancellationToken);
            
            if (!response.Success)
                return StatusCode(response.StatusCode, new { response.Message, response.Errors });

            return Ok(response);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("{leaseId}/signature-status")]
        [RequireFeatureReady(FeatureKeys.ESignature)]
        public async Task<IActionResult> GetLeaseSignatureStatus(long leaseId, CancellationToken cancellationToken)
        {
            var leaseResponse = await _leaseService.GetLeaseById(leaseId);
            if (!leaseResponse.Success || leaseResponse.Data == null)
                return NotFound(new { Message = "Lease not found" });

            var lease = leaseResponse.Data;
            if (string.IsNullOrEmpty(lease.LeaseAgreement?.DocuSignEnvelopeId))
                return BadRequest(new { Message = "Lease has not been sent for signature" });

            var statusResponse = await _eSignatureService.GetSignatureStatus(lease.LeaseAgreement.DocuSignEnvelopeId, cancellationToken);
            if (!statusResponse.Success)
                return StatusCode(statusResponse.StatusCode, new
                {
                    statusResponse.Message,
                    statusResponse.Errors
                });

            return Ok(statusResponse);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId}/cancel-signature")]
        [RequireFeatureReady(FeatureKeys.ESignature)]
        public async Task<IActionResult> CancelLeaseSignature(long leaseId, [FromBody] string? reason, CancellationToken cancellationToken)
        {
            if (!await RequireLeaseManagementPermissionAsync(cancellationToken)) return Forbid();
            var cancelResponse = await _leaseService.CancelLeaseSignatureAsync(leaseId, reason, cancellationToken);
            if (!cancelResponse.Success)
                return StatusCode(cancelResponse.StatusCode, new
                {
                    cancelResponse.Message,
                    cancelResponse.Errors
                });

            return Ok(cancelResponse);
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId}/sync-signature-status")]
        [RequireFeatureReady(FeatureKeys.ESignature)]
        public async Task<IActionResult> SyncSignatureStatus(long leaseId, CancellationToken cancellationToken)
        {
            if (!await RequireLeaseManagementPermissionAsync(cancellationToken)) return Forbid();
            var landlordEmail = User?.FindFirst(ClaimTypes.Email)?.Value ?? 
                              User?.FindFirst("email")?.Value;

            var response = await _leaseService.SyncLeaseSignatureStatusAsync(leaseId, landlordEmail, cancellationToken);
            
            if (!response.Success)
                return StatusCode(response.StatusCode, new { response.Message, response.Errors });

            return Ok(new
            {
                success = true,
                data = response.Data,
                message = "Signature status synced successfully"
            });
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpGet("{leaseId}/signing-url")]
        [RequireFeatureReady(FeatureKeys.ESignature)]
        public async Task<IActionResult> GetLandlordSigningUrl(long leaseId, CancellationToken cancellationToken)
        {
            var leaseResponse = await _leaseService.GetLeaseById(leaseId);
            if (!leaseResponse.Success || leaseResponse.Data == null)
                return NotFound(new { Message = "Lease not found" });

            var lease = leaseResponse.Data;
            if (string.IsNullOrEmpty(lease.LeaseAgreement?.DocuSignEnvelopeId))
                return BadRequest(new { Message = "Lease has not been sent for signature" });

            // Get signature status to check if already signed
            var statusResponse = await _eSignatureService.GetSignatureStatus(lease.LeaseAgreement.DocuSignEnvelopeId, cancellationToken);
            if (!statusResponse.Success)
                return StatusCode(statusResponse.StatusCode, new
                {
                    statusResponse.Message,
                    statusResponse.Errors
                });

            // Check if already completed
            if (statusResponse.Data?.Status == "completed" || statusResponse.Data?.Status == "signed")
            {
                return Ok(new { 
                    Success = true, 
                    AlreadySigned = true,
                    CompletedAt = statusResponse.Data.CompletedAt,
                    Message = "This lease has already been fully signed."
                });
            }

            // Return message directing to email
            return Ok(new { 
                Success = true, 
                Message = "Please check your email for the DocuSign signing link. DocuSign sends a secure signing link to your email address when the lease is sent for signature.",
                Status = statusResponse.Data?.Status,
                Note = "If you cannot find the email, check your spam folder or use the 'Resend' button to receive a new signing link."
            });
        }

        [Authorize(Roles = "Landlord,Admin")]
        [HttpPost("{leaseId}/resend-signature")]
        [RequireFeatureReady(FeatureKeys.ESignature)]
        public async Task<IActionResult> ResendLeaseSignature(long leaseId, CancellationToken cancellationToken)
        {
            if (!await RequireLeaseManagementPermissionAsync(cancellationToken)) return Forbid();
            var resendResponse = await _leaseService.ResendLeaseSignatureAsync(leaseId, cancellationToken);
            if (!resendResponse.Success)
                return StatusCode(resendResponse.StatusCode, new
                {
                    resendResponse.Message,
                    resendResponse.Errors
                });

            return Ok(resendResponse);
        }

    }
}
