
using AutoMapper;
using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Admin;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Tenant;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.ESignatureService;
using brownstone_hub_api.Utils;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace brownstone_hub_api.Repositories.Leases
{
    public partial class LeaseRepository(DataContext context, ILogger<LeaseRepository> logger, IMapper mapper) : ILeaseRepository
    {
        private readonly DataContext _context = context;
        private readonly ILogger<LeaseRepository> _logger = logger;
        private readonly IMapper _mapper = mapper;

        private async Task ValidateTermAsync(long unitId, long excludeLeaseId, DateTime? start, DateTime? end)
        {
            if (!start.HasValue || !end.HasValue || end.Value.Date < start.Value.Date)
                throw new InvalidOperationException("A finalized lease requires a valid start date and end date.");
            var collision = await _context.Leases.AsNoTracking().AnyAsync(other =>
                other.UnitId == unitId && other.Id != excludeLeaseId && !other.IsDeleted && other.IsActive &&
                (other.LeaseAgreement == null || other.LeaseAgreement.IsDrafted != true) &&
                (!other.EndDate.HasValue || other.EndDate.Value.Date > start.Value.Date) &&
                (!other.StartDate.HasValue || other.StartDate.Value.Date < end.Value.Date));
            if (collision)
                throw new InvalidOperationException("Lease dates overlap an existing finalized lease for this unit.");
        }

        /// <summary>
        /// Extracts just the street address (street number + route) from a full address string.
        /// Removes city, state, and zip code.
        /// </summary>
        private string ExtractStreetAddressOnly(string? fullAddress)
        {
            if (string.IsNullOrWhiteSpace(fullAddress))
                return string.Empty;

            // Split by comma to separate address components
            var parts = fullAddress.Split(',');
            
            // The first part is typically the street address (street number + route)
            // Remove any trailing/leading whitespace
            var streetAddress = parts[0].Trim();
            
            return streetAddress;
        }

        public async Task<LoadLeaseDto> AddLease(UpdateLeaseDto lease, long? organizationId = null)
        {
            // Validate UnitId is provided and valid
            if (lease.UnitId <= 0)
            {
                throw new ArgumentException("UnitId is required and must be greater than 0");
            }

            // Verify the unit exists - explicitly exclude Lease to avoid loading deleted leases
            var unit = await _context.Units
                .Include(u => u.Property)
                .FirstOrDefaultAsync(u => u.Id == lease.UnitId);

            if (unit == null)
            {
                throw new KeyNotFoundException($"Unit with ID {lease.UnitId} not found");
            }

            await using var transaction = _context.Database.IsRelational() && _context.Database.CurrentTransaction == null
                ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable)
                : null;
            // Serialize with rental-mode changes before re-reading the unit's mode.
            if (_context.Database.IsSqlServer())
                await _context.Database.SqlQueryRaw<long>(
                    "SELECT Id AS Value FROM [property].[Units] WITH (UPDLOCK, HOLDLOCK) WHERE Id = {0}", lease.UnitId)
                    .SingleOrDefaultAsync();
            if (organizationId.HasValue && unit.Property.OrganizationId != organizationId.Value)
                throw new KeyNotFoundException("Unit not found in this organization");
            // Re-read inside the serializable transaction: the service's earlier unit check
            // can race a mode switch. Do not rely on the tracked pre-transaction entity.
            var currentMode = await _context.Units.AsNoTracking()
                .Where(u => u.Id == lease.UnitId)
                .Select(u => u.RentalMode)
                .SingleAsync();
            if (currentMode != brownstone_hub_api.Enums.ERentalMode.LongTerm)
                throw new InvalidOperationException("Long-term leases cannot be created for short-term units.");
            var hasPriorLease = await _context.Leases.AnyAsync(l => l.UnitId == lease.UnitId && !l.IsDeleted);
            if (lease.IsDrafted != true)
                await ValidateTermAsync(lease.UnitId, 0, lease.StartDate, lease.EndDate);

            var isDraft = lease.IsDrafted == true;
            var newLease = _mapper.Map<Lease>(lease);
            var application = await GetApplicationForLeaseCreationAsync(lease, unit, organizationId);
            var linkExistingTenants = application == null && !hasPriorLease;

            // Set only the UnitId foreign key - DO NOT set the Unit navigation property
            // Setting the navigation property causes EF Core to think we're reassigning
            // the Unit's Lease, which severs the existing relationship
            newLease.UnitId = lease.UnitId;
            
            // Drafts intentionally preserve missing details as null and remain inactive.
            if (lease.Id == 0)
            {
                newLease.IsActive = !isDraft;
                newLease.CustomDateSelected = lease.CustomDateSelected ?? false;
            }
            else
            {
                // For updates, use the value from the DTO
                newLease.IsActive = lease.IsActive;
                // For updates, preserve existing values if not provided
                newLease.CustomDateSelected = lease.CustomDateSelected;
            }

            // Set organizationId - prioritize DTO, then parameter, then get from property
            if (lease.OrganizationId.HasValue)
            {
                newLease.OrganizationId = lease.OrganizationId.Value;
            }
            else if (organizationId.HasValue)
            {
                newLease.OrganizationId = organizationId.Value;
            }
            else if (unit.Property?.OrganizationId != null)
            {
                newLease.OrganizationId = unit.Property.OrganizationId;
            }

            // Auto-generate lease name if not provided
            if (string.IsNullOrWhiteSpace(newLease.Name) && unit.Property != null)
            {
                // Extract just the street address (no city/state/zip)
                var streetAddress = ExtractStreetAddressOnly(unit.Property.StreetAddress ?? unit.Property.Name ?? "");
                var startDate = newLease.StartDate ?? DateTime.Now;
                var monthYear = startDate.ToString("MMMM yyyy");
                newLease.Name = $"{streetAddress} - {monthYear}";
            }

            await _context.Leases.AddAsync(newLease);
            if (application != null)
            {
                application.ConvertedToLease = newLease;
                application.UnitId ??= unit.Id;
                application.UpdatedAt = DateTime.UtcNow;
            }
            await _context.SaveChangesAsync();

            if (lease.IsDrafted.HasValue)
            {
                var agreement = new LeaseAgreement
                {
                    LeaseId = newLease.Id,
                    IsDrafted = isDraft
                };
                await _context.LeaseAgreements.AddAsync(agreement);
                await _context.SaveChangesAsync();
                newLease.LeaseAgreement = agreement;
            }

            // Link only tenants already assigned to this unit (UnitId set). Imported/new tenants (UnitId null) stay org-only until the user assigns them.
            var tenantsToLink = await _context.Tenants
                .Where(t => linkExistingTenants && t.UnitId == lease.UnitId &&
                           !t.IsDeleted &&
                           !t.TenantLeases.Any(tl => tl.LeaseId == newLease.Id))
                .ToListAsync();

            if (tenantsToLink.Any())
            {
                var tenantLeases = tenantsToLink.Select(tenant => new TenantLease
                {
                    TenantId = tenant.Id,
                    LeaseId = newLease.Id,
                    CreatedAt = DateTime.Now
                }).ToList();

            await _context.TenantLeases.AddRangeAsync(tenantLeases);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Created {Count} TenantLease record(s) for lease ID {LeaseId} for property {PropertyId}, unit {UnitId}", 
                tenantLeases.Count, newLease.Id, unit.PropertyId, lease.UnitId);
            }

            // Create LeaseFee records if provided
            if (lease.Fees != null && lease.Fees.Any())
            {
                var leaseFees = lease.Fees.Select(fee => new LeaseFee
                {
                    LeaseId = newLease.Id,
                    OrganizationId = newLease.OrganizationId,
                    Name = fee.Name,
                    Amount = fee.Amount,
                    DueDate = fee.DueDate,
                    // Late Fee Configuration Fields
                    IsLateFee = fee.IsLateFee,
                    LateFeeType = fee.LateFeeType,
                    FeeType = fee.FeeType,
                    PercentValue = fee.PercentValue,
                    AppliedAfterDays = fee.AppliedAfterDays,
                    StartingAfterDays = fee.StartingAfterDays,
                    LimitType = fee.LimitType,
                    LimitDays = fee.LimitDays,
                    LimitAmount = fee.LimitAmount,
                    LimitAmountType = fee.LimitAmountType,
                    CreatedAt = DateTime.UtcNow
                }).ToList();

                await _context.LeaseFees.AddRangeAsync(leaseFees);
                await _context.SaveChangesAsync();
                _logger.LogInformation("Created {Count} LeaseFee record(s) for lease ID {LeaseId}", 
                    leaseFees.Count, newLease.Id);
            }

            // Create other move-in deposit records if provided.
            if (lease.LeaseDeposits != null && lease.LeaseDeposits.Any())
            {
                var leaseDeposits = lease.LeaseDeposits.Select((deposit, index) => new LeaseDeposit
                {
                    LeaseId = newLease.Id,
                    OrganizationId = newLease.OrganizationId,
                    Name = deposit.Name,
                    Amount = deposit.Amount,
                    DueDate = deposit.DueDate,
                    SortOrder = deposit.SortOrder != 0 ? deposit.SortOrder : index,
                    CreatedAt = DateTime.UtcNow
                }).ToList();

                await _context.LeaseDeposits.AddRangeAsync(leaseDeposits);
                await _context.SaveChangesAsync();
                _logger.LogInformation("Created {Count} LeaseDeposit record(s) for lease ID {LeaseId}",
                    leaseDeposits.Count, newLease.Id);
            }

            // People are lease-owned and must persist on standalone creation too (the broad
            // mapper deliberately ignores these collections). Never trust client child IDs.
            if (lease.LeaseLandlords != null)
                _context.LeaseLandlords.AddRange(lease.LeaseLandlords.Select(x => new LeaseLandlord
                {
                    LeaseId = newLease.Id, EntityType = x.EntityType ?? "Individual",
                    FirstName = x.FirstName, LastName = x.LastName, CompanyName = x.CompanyName,
                    Email = x.Email, Phone = x.Phone, StreetAddress = x.StreetAddress, Unit = x.Unit,
                    City = x.City, State = x.State, ZipCode = x.ZipCode, SortOrder = x.SortOrder
                }));
            if (lease.LeaseCoSigners != null)
                _context.LeaseCoSigners.AddRange(lease.LeaseCoSigners.Select(x => new LeaseCoSigner
                {
                    LeaseId = newLease.Id, FirstName = x.FirstName, LastName = x.LastName,
                    Email = x.Email, SortOrder = x.SortOrder
                }));
            if (lease.LeaseAdditionalSigners != null)
                _context.LeaseAdditionalSigners.AddRange(lease.LeaseAdditionalSigners.Select(x => new LeaseAdditionalSigner
                {
                    LeaseId = newLease.Id, FirstName = x.FirstName, LastName = x.LastName,
                    Email = x.Email, SortOrder = x.SortOrder
                }));
            if (lease.LeaseOccupants != null)
                _context.LeaseOccupants.AddRange(lease.LeaseOccupants.Select(x => new LeaseOccupant
                {
                    LeaseId = newLease.Id, FirstName = x.FirstName ?? string.Empty, LastName = x.LastName ?? string.Empty,
                    Email = x.Email, SortOrder = x.SortOrder
                }));

            // Utilities, Maintenance, & Keys: create default utility and maintenance rows for new lease
            await AddDefaultUtilityAndMaintenanceForLeaseAsync(newLease.Id, newLease.OrganizationId);
            if (transaction != null) await transaction.CommitAsync();

            var result = _mapper.Map<LoadLeaseDto>(newLease);
            if (application != null)
                result.ApplicationSigner = ToApplicationSigner(application);
            return result;
        }

        private static readonly (string Name, bool IsRequired)[] DefaultUtilities =
        [
            ("Electricity", true),
            ("Gas", true),
            ("Sewer / Septic", true),
            ("Trash", true),
            ("Water", true),
            ("Cable / Satellite", false),
            ("HOA / Condo Fee", false),
            ("Internet", false),
            ("Landscaping", false),
            ("Phone", false),
            ("Snow Removal", false)
        ];

        private static readonly (string Name, string Responsibility, string? Description)[] DefaultMaintenance =
        [
            ("Appliance repair", "Landlord", null),
            ("Furnace filters", "Tenant", null),
            ("Garage door service", "Landlord", null),
            ("Pest control (common)", "Tenant", "e.g., cockroaches, ants, spiders, rodents"),
            ("Pest control (affecting structure)", "Landlord", "e.g., termites, carpenter ants, rodents if exclusion services are needed"),
            ("Leaky faucet", "Landlord", null),
            ("Lightbulbs", "Tenant", null),
            ("Resetting breakers/fuses", "Tenant", null),
            ("Running toilet", "Landlord", null),
            ("Smoke/CO2 alarm batteries", "Tenant", null),
            ("Smoke/CO2 alarm unit replacement", "Landlord", null),
            ("Sprinkler repairs", "Tenant", null),
            ("Sprinklers - seasonal turn on/off", "Tenant", null)
        ];

        private async Task AddDefaultUtilityAndMaintenanceForLeaseAsync(long leaseId, long? organizationId)
        {
            var utilities = DefaultUtilities.Select(u => new UtilityServiceResponsibility
            {
                LeaseId = leaseId,
                OrganizationId = organizationId,
                Name = u.Name,
                Responsibility = "Tenant",
                IsRequired = u.IsRequired
            }).ToList();
            await _context.UtilityServiceResponsibilities.AddRangeAsync(utilities);

            var maintenance = DefaultMaintenance.Select(m => new MaintenanceResponsibility
            {
                LeaseId = leaseId,
                OrganizationId = organizationId,
                Name = m.Name,
                Description = m.Description,
                Responsibility = m.Responsibility
            }).ToList();
            await _context.MaintenanceResponsibilities.AddRangeAsync(maintenance);

            await _context.SaveChangesAsync();
            _logger.LogInformation("Created default utility and maintenance rows for lease ID {LeaseId}", leaseId);
        }

        public async Task<LoadLeaseDto> UpdateLease(UpdateLeaseDto lease)
        {
            // Validate UnitId is provided and valid
            if (lease.UnitId <= 0)
            {
                throw new ArgumentException("UnitId is required and must be greater than 0");
            }

            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable)
                : null;
            if (_context.Database.IsSqlServer())
                await _context.Database.SqlQueryRaw<long>(
                    "SELECT Id AS Value FROM [property].[Units] WITH (UPDLOCK, HOLDLOCK) WHERE Id = {0}", lease.UnitId)
                    .SingleOrDefaultAsync();
            var currentMode = await _context.Units.AsNoTracking()
                .Where(u => u.Id == lease.UnitId).Select(u => u.RentalMode).SingleOrDefaultAsync();
            if (currentMode != ERentalMode.LongTerm)
                throw new InvalidOperationException("Long-term leases cannot be updated for short-term units.");
            var existingLease = await _context.Leases
                .FirstOrDefaultAsync(l => l.Id == lease.Id) ?? throw new KeyNotFoundException("Lease not found");

            var existingMonthToMonthEndDate =
                existingLease.LeaseLength == -1 && existingLease.AutoRenewLease
                    ? existingLease.EndDate?.Date
                    : null;

            // Preserve OrganizationId so a null in the DTO doesn't overwrite it
            var existingOrganizationId = existingLease.OrganizationId;
            // Preserve rent/deposit/fees fields so partial updates from other steps don't clear them
            var existingRentDepositFees = new
            {
                existingLease.RentDueDay,
                existingLease.RentFrequency,
                existingLease.ProratedRentDue,
                existingLease.IsProratedRent,
                existingLease.ProratedRentAmount,
                existingLease.ProrationMethod,
                existingLease.PetDepositAmount,
                existingLease.RentCollectionByPlatform,
                existingLease.RentCollectionOther,
                existingLease.RentCollectionOtherOptions,
                existingLease.RentCollectionOtherSpecify
            };
            // Preserve Provisions & Attachments fields so partial updates from other steps don't clear them
            var existingProvisions = new
            {
                existingLease.IncludeEarlyTerminationClause,
                existingLease.EarlyTerminationClauseText,
                existingLease.AdditionalTerms,
                existingLease.BuiltBefore1978,
                existingLease.AwareOfLeadPaint,
                existingLease.LeadPaintExplanation,
                existingLease.HasLeadPaintRecords,
                existingLease.LeadPaintRecordsExplanation
            };
            var existingAutoRenew = new
            {
                existingLease.AutoRenewLease,
                existingLease.AutoRenewLeaseLength,
                existingLease.AutoRenewRentIncrement,
                existingLease.AutoRenewRentIncrementType,
                existingLease.AutoRenewRentIncrementValue,
                existingLease.CreateChecklistOnStartDate
            };

            // Verify the unit exists
            var unit = await _context.Units
                .Include(u => u.Property)
                .FirstOrDefaultAsync(u => u.Id == lease.UnitId);

            if (unit == null)
            {
                throw new KeyNotFoundException($"Unit with ID {lease.UnitId} not found");
            }

            // Map properties from DTO to existing lease (Unit property is ignored in AutoMapper config)
            if (existingLease.UnitId != lease.UnitId || unit.Property.OrganizationId != existingOrganizationId)
                throw new KeyNotFoundException("Lease not found in this unit and organization");
            if (lease.IsDrafted != true && (lease.IsDrafted == false || lease.IsActive || existingLease.IsActive))
                await ValidateTermAsync(lease.UnitId, lease.Id, lease.StartDate ?? existingLease.StartDate,
                    lease.EndDate ?? (lease.StartDate.HasValue ? lease.StartDate.Value.AddYears(1) : existingLease.EndDate));
            _mapper.Map(lease, existingLease);

            if (lease.IsDrafted == true)
                existingLease.IsActive = false;

            // Don't overwrite OrganizationId with null when the client doesn't send it (e.g. partial updates, spread from GET that didn't include it)
            if (!lease.OrganizationId.HasValue)
                existingLease.OrganizationId = existingOrganizationId ?? unit.Property?.OrganizationId;

            // Set the UnitId and Unit navigation property to establish the relationship
            // This ensures EF Core knows the relationship is valid
            existingLease.UnitId = lease.UnitId;
            existingLease.Unit = unit; // Set the navigation property to the tracked unit entity

            // Restore rent/deposit/fees fields when DTO did not provide a value (partial update from another step)
            if (!lease.RentDueDay.HasValue) existingLease.RentDueDay = existingRentDepositFees.RentDueDay;
            if (string.IsNullOrEmpty(lease.RentFrequency)) existingLease.RentFrequency = existingRentDepositFees.RentFrequency;
            if (!lease.ProratedRentDue.HasValue) existingLease.ProratedRentDue = existingRentDepositFees.ProratedRentDue;
            if (!lease.IsProratedRent.HasValue) existingLease.IsProratedRent = existingRentDepositFees.IsProratedRent;
            if (lease.IsProratedRent == false || lease.ProratedRentDue == false)
            {
                existingLease.ProratedRentAmount = null;
                existingLease.ProrationMethod = null;
            }
            else
            {
                if (!lease.ProratedRentAmount.HasValue) existingLease.ProratedRentAmount = existingRentDepositFees.ProratedRentAmount;
                if (lease.ProrationMethod == null) existingLease.ProrationMethod = existingRentDepositFees.ProrationMethod;
            }
            if (!lease.PetDepositAmount.HasValue) existingLease.PetDepositAmount = existingRentDepositFees.PetDepositAmount;
            if (!lease.RentCollectionByPlatform.HasValue) existingLease.RentCollectionByPlatform = existingRentDepositFees.RentCollectionByPlatform;
            if (!lease.RentCollectionOther.HasValue) existingLease.RentCollectionOther = existingRentDepositFees.RentCollectionOther;
            if (lease.RentCollectionOtherOptions == null) existingLease.RentCollectionOtherOptions = existingRentDepositFees.RentCollectionOtherOptions;
            if (lease.RentCollectionOtherSpecify == null) existingLease.RentCollectionOtherSpecify = existingRentDepositFees.RentCollectionOtherSpecify;

            // Restore auto-renew when DTO did not provide values (partial update from another step)
            if (!lease.AutoRenewLease.HasValue) existingLease.AutoRenewLease = existingAutoRenew.AutoRenewLease;
            if (!lease.AutoRenewLeaseLength.HasValue) existingLease.AutoRenewLeaseLength = existingAutoRenew.AutoRenewLeaseLength;
            if (!lease.AutoRenewRentIncrement.HasValue) existingLease.AutoRenewRentIncrement = existingAutoRenew.AutoRenewRentIncrement;
            if (lease.AutoRenewRentIncrementType == null) existingLease.AutoRenewRentIncrementType = existingAutoRenew.AutoRenewRentIncrementType;
            if (!lease.AutoRenewRentIncrementValue.HasValue) existingLease.AutoRenewRentIncrementValue = existingAutoRenew.AutoRenewRentIncrementValue;
            if (!lease.CreateChecklistOnStartDate.HasValue) existingLease.CreateChecklistOnStartDate = existingAutoRenew.CreateChecklistOnStartDate;

            // Auto-renew owns the end date for an active month-to-month lease. Never let a
            // stale edit move it behind the latest value read from the database.
            if (existingMonthToMonthEndDate.HasValue &&
                lease.LeaseLength == -1 &&
                lease.AutoRenewLease != false &&
                (!lease.EndDate.HasValue || lease.EndDate.Value.Date < existingMonthToMonthEndDate.Value))
            {
                lease.EndDate = existingMonthToMonthEndDate.Value;
                existingLease.EndDate = existingMonthToMonthEndDate.Value;
            }

            // Restore Provisions & Attachments when DTO did not provide values (partial update from another step)
            if (!lease.IncludeEarlyTerminationClause.HasValue) existingLease.IncludeEarlyTerminationClause = existingProvisions.IncludeEarlyTerminationClause;
            if (lease.EarlyTerminationClauseText == null) existingLease.EarlyTerminationClauseText = existingProvisions.EarlyTerminationClauseText;
            if (lease.AdditionalTerms == null) existingLease.AdditionalTerms = existingProvisions.AdditionalTerms;
            if (!lease.BuiltBefore1978.HasValue) existingLease.BuiltBefore1978 = existingProvisions.BuiltBefore1978;
            if (!lease.AwareOfLeadPaint.HasValue) existingLease.AwareOfLeadPaint = existingProvisions.AwareOfLeadPaint;
            if (lease.LeadPaintExplanation == null) existingLease.LeadPaintExplanation = existingProvisions.LeadPaintExplanation;
            if (!lease.HasLeadPaintRecords.HasValue) existingLease.HasLeadPaintRecords = existingProvisions.HasLeadPaintRecords;
            if (lease.LeadPaintRecordsExplanation == null) existingLease.LeadPaintRecordsExplanation = existingProvisions.LeadPaintRecordsExplanation;

            // Handle nullable dates - only update if provided, otherwise keep existing values
            if (lease.StartDate.HasValue)
            {
                existingLease.StartDate = lease.StartDate.Value;
            }
            if (lease.EndDate.HasValue)
            {
                existingLease.EndDate = lease.EndDate.Value;
            }
            // If StartDate is provided but EndDate is not, and we need to set a default EndDate
            else if (lease.StartDate.HasValue && !lease.EndDate.HasValue)
            {
                existingLease.EndDate = lease.StartDate.Value.AddYears(1);
            }

            existingLease.UpdatedAt = DateTime.UtcNow;

            var existingAgreement = await _context.LeaseAgreements
                .FirstOrDefaultAsync(la => la.LeaseId == existingLease.Id);
            if (lease.IsDrafted.HasValue)
            {
                if (existingAgreement == null)
                {
                    existingAgreement = new LeaseAgreement
                    {
                        LeaseId = existingLease.Id,
                        IsDrafted = lease.IsDrafted.Value
                    };
                    await _context.LeaseAgreements.AddAsync(existingAgreement);
                }
                else
                {
                    existingAgreement.IsDrafted = lease.IsDrafted.Value;
                }
            }
            if (existingAgreement != null &&
                (existingAgreement.LandlordSignedAt.HasValue ||
                 existingAgreement.SignatureCompletedAt.HasValue ||
                 existingAgreement.SignatureStatus == ESignatureStatus.Completed ||
                 !string.IsNullOrEmpty(existingAgreement.DocuSignEnvelopeId)))
            {
                existingAgreement.SignatureStatus = ESignatureStatus.NotSent;
                existingAgreement.DocuSignEnvelopeId = null;
                existingAgreement.SignatureSentAt = null;
                existingAgreement.SignatureCompletedAt = null;
                existingAgreement.SignatureExpiresAt = null;
                existingAgreement.LandlordSignature = null;
                existingAgreement.LandlordSignedAt = null;
                existingAgreement.LandlordSignedBy = null;
                existingAgreement.SignedDocumentBlobName = null;
                existingAgreement.SignedDocumentBlobUrl = null;

                var tenantLeaseSignatures = await _context.TenantLeases
                    .Where(tl => tl.LeaseId == existingLease.Id && tl.TenantSignedAt != null)
                    .ToListAsync();
                foreach (var tenantLease in tenantLeaseSignatures)
                {
                    tenantLease.TenantSignedAt = null;
                }
            }

            await _context.SaveChangesAsync();

            // Update LeaseFee records - delete existing and create new ones
            if (lease.Fees != null)
            {
                // Delete existing fees for this lease
                var existingFees = await _context.LeaseFees
                    .Where(f => f.LeaseId == existingLease.Id)
                    .ToListAsync();
                
                if (existingFees.Any())
                {
                    _context.LeaseFees.RemoveRange(existingFees);
                    await _context.SaveChangesAsync();
                }

                // Add new fees if provided
                if (lease.Fees.Any())
                {
                    var leaseFees = lease.Fees.Select(fee => new LeaseFee
                    {
                        LeaseId = existingLease.Id,
                        OrganizationId = existingLease.OrganizationId,
                        Name = fee.Name,
                        Amount = fee.Amount,
                        DueDate = fee.DueDate,
                        // Late Fee Configuration Fields
                        IsLateFee = fee.IsLateFee,
                        LateFeeType = fee.LateFeeType,
                        FeeType = fee.FeeType,
                        PercentValue = fee.PercentValue,
                        AppliedAfterDays = fee.AppliedAfterDays,
                        StartingAfterDays = fee.StartingAfterDays,
                        LimitType = fee.LimitType,
                        LimitDays = fee.LimitDays,
                        LimitAmount = fee.LimitAmount,
                        LimitAmountType = fee.LimitAmountType,
                        CreatedAt = DateTime.UtcNow
                    }).ToList();

                    await _context.LeaseFees.AddRangeAsync(leaseFees);
                    await _context.SaveChangesAsync();
                    _logger.LogInformation("Updated {Count} LeaseFee record(s) for lease ID {LeaseId}", 
                        leaseFees.Count, existingLease.Id);
                }
            }

            // Pets, Smoking, & Other: PetsAllowed and SmokingAllowed
            if (lease.PetsAllowed.HasValue) existingLease.PetsAllowed = lease.PetsAllowed.Value;
            if (lease.SmokingAllowed != null) existingLease.SmokingAllowed = lease.SmokingAllowed;

            // Pets: replace existing
            if (lease.Pets != null)
            {
                var existingPets = await _context.Pets.Where(p => p.LeaseId == existingLease.Id).ToListAsync();
                if (existingPets.Any())
                {
                    _context.Pets.RemoveRange(existingPets);
                    await _context.SaveChangesAsync();
                }
                if (lease.Pets.Any())
                {
                    var pets = lease.Pets.Select(p => new Pet
                    {
                        LeaseId = existingLease.Id,
                        OrganizationId = existingLease.OrganizationId,
                        Type = p.Type,
                        Breed = p.Breed,
                        Weight = p.Weight,
                        Age = p.Age,
                        CreatedAt = DateTime.UtcNow
                    }).ToList();
                    await _context.Pets.AddRangeAsync(pets);
                    await _context.SaveChangesAsync();
                }
            }

            // Parking: upsert (one per lease)
            if (lease.Parking != null)
            {
                var existingParking = await _context.Parking.FirstOrDefaultAsync(p => p.LeaseId == existingLease.Id);
                if (existingParking != null)
                {
                    existingParking.IncludeParkingRules = lease.Parking.IncludeParkingRules;
                    existingParking.ParkingTypes = lease.Parking.ParkingTypes;
                    existingParking.CustomRules = lease.Parking.CustomRules;
                    existingParking.UpdatedAt = DateTime.UtcNow;
                    _context.Parking.Update(existingParking);
                }
                else
                {
                    var parking = new Parking
                    {
                        LeaseId = existingLease.Id,
                        OrganizationId = existingLease.OrganizationId,
                        IncludeParkingRules = lease.Parking.IncludeParkingRules,
                        ParkingTypes = lease.Parking.ParkingTypes,
                        CustomRules = lease.Parking.CustomRules,
                        CreatedAt = DateTime.UtcNow
                    };
                    await _context.Parking.AddAsync(parking);
                }
                await _context.SaveChangesAsync();
            }

            // Utilities, Maintenance, & Keys: scalars
            if (lease.HasSharedUtilities.HasValue) existingLease.HasSharedUtilities = lease.HasSharedUtilities.Value;
            if (lease.SharedUtilitiesDisclosure != null) existingLease.SharedUtilitiesDisclosure = lease.SharedUtilitiesDisclosure;
            if (lease.MaintenanceNotificationMethods != null) existingLease.MaintenanceNotificationMethods = lease.MaintenanceNotificationMethods;

            // UtilityServiceResponsibility: replace (client sends full list including required five)
            if (lease.UtilityServiceResponsibilities != null)
            {
                var existingUtils = await _context.UtilityServiceResponsibilities.Where(p => p.LeaseId == existingLease.Id).ToListAsync();
                if (existingUtils.Any())
                {
                    _context.UtilityServiceResponsibilities.RemoveRange(existingUtils);
                    await _context.SaveChangesAsync();
                }
                foreach (var dto in lease.UtilityServiceResponsibilities)
                {
                    _context.UtilityServiceResponsibilities.Add(new UtilityServiceResponsibility
                    {
                        LeaseId = existingLease.Id,
                        OrganizationId = existingLease.OrganizationId,
                        Name = dto.Name ?? string.Empty,
                        Responsibility = dto.Responsibility ?? "Tenant",
                        IsRequired = dto.IsRequired
                    });
                }
                if (lease.UtilityServiceResponsibilities.Any())
                    await _context.SaveChangesAsync();
            }

            // MaintenanceResponsibility: replace
            if (lease.MaintenanceResponsibilities != null)
            {
                var existingMaint = await _context.MaintenanceResponsibilities.Where(p => p.LeaseId == existingLease.Id).ToListAsync();
                if (existingMaint.Any())
                {
                    _context.MaintenanceResponsibilities.RemoveRange(existingMaint);
                    await _context.SaveChangesAsync();
                }
                foreach (var dto in lease.MaintenanceResponsibilities)
                {
                    _context.MaintenanceResponsibilities.Add(new MaintenanceResponsibility
                    {
                        LeaseId = existingLease.Id,
                        OrganizationId = existingLease.OrganizationId,
                        Name = dto.Name ?? string.Empty,
                        Description = dto.Description,
                        Responsibility = dto.Responsibility ?? "Landlord"
                    });
                }
                if (lease.MaintenanceResponsibilities.Any())
                    await _context.SaveChangesAsync();
            }

            // LeaseKeys: replace
            if (lease.LeaseKeys != null)
            {
                var existingKeys = await _context.LeaseKeys.Where(p => p.LeaseId == existingLease.Id).ToListAsync();
                if (existingKeys.Any())
                {
                    _context.LeaseKeys.RemoveRange(existingKeys);
                    await _context.SaveChangesAsync();
                }
                foreach (var dto in lease.LeaseKeys)
                {
                    _context.LeaseKeys.Add(new LeaseKey
                    {
                        LeaseId = existingLease.Id,
                        OrganizationId = existingLease.OrganizationId,
                        KeyType = dto.KeyType ?? "Property",
                        Copies = dto.Copies
                    });
                }
                if (lease.LeaseKeys.Any())
                    await _context.SaveChangesAsync();
            }

            // People on Lease: scalar fields
            if (lease.AddTenantsLater.HasValue) existingLease.AddTenantsLater = lease.AddTenantsLater.Value;
            if (lease.TenantMailingAddressDiffers.HasValue) existingLease.TenantMailingAddressDiffers = lease.TenantMailingAddressDiffers.Value;
            if (lease.TenantMailingStreetAddress != null) existingLease.TenantMailingStreetAddress = lease.TenantMailingStreetAddress;
            if (lease.TenantMailingUnit != null) existingLease.TenantMailingUnit = lease.TenantMailingUnit;
            if (lease.TenantMailingCity != null) existingLease.TenantMailingCity = lease.TenantMailingCity;
            if (lease.TenantMailingState != null) existingLease.TenantMailingState = lease.TenantMailingState;
            if (lease.TenantMailingZipCode != null) existingLease.TenantMailingZipCode = lease.TenantMailingZipCode;

            // People on Lease: replace LeaseLandlords, LeaseCoSigners, LeaseAdditionalSigners
            if (lease.LeaseLandlords != null)
            {
                var existingLandlords = await _context.LeaseLandlords.Where(x => x.LeaseId == existingLease.Id).ToListAsync();
                _context.LeaseLandlords.RemoveRange(existingLandlords);
                var sortOrder = 0;
                foreach (var dto in lease.LeaseLandlords)
                {
                    _context.LeaseLandlords.Add(new LeaseLandlord
                    {
                        LeaseId = existingLease.Id,
                        EntityType = dto.EntityType ?? "Individual",
                        FirstName = dto.FirstName,
                        LastName = dto.LastName,
                        CompanyName = dto.CompanyName,
                        Email = dto.Email,
                        Phone = dto.Phone,
                        StreetAddress = dto.StreetAddress,
                        Unit = dto.Unit,
                        City = dto.City,
                        State = dto.State,
                        ZipCode = dto.ZipCode,
                        SortOrder = dto.SortOrder
                    });
                    sortOrder++;
                }
            }
            if (lease.LeaseCoSigners != null)
            {
                var existingCoSigners = await _context.LeaseCoSigners.Where(x => x.LeaseId == existingLease.Id).ToListAsync();
                _context.LeaseCoSigners.RemoveRange(existingCoSigners);
                foreach (var dto in lease.LeaseCoSigners)
                {
                    _context.LeaseCoSigners.Add(new LeaseCoSigner
                    {
                        LeaseId = existingLease.Id,
                        FirstName = dto.FirstName,
                        LastName = dto.LastName,
                        Email = dto.Email,
                        SortOrder = dto.SortOrder
                    });
                }
            }
            if (lease.LeaseAdditionalSigners != null)
            {
                var existingAddl = await _context.LeaseAdditionalSigners.Where(x => x.LeaseId == existingLease.Id).ToListAsync();
                _context.LeaseAdditionalSigners.RemoveRange(existingAddl);
                foreach (var dto in lease.LeaseAdditionalSigners)
                {
                    _context.LeaseAdditionalSigners.Add(new LeaseAdditionalSigner
                    {
                        LeaseId = existingLease.Id,
                        FirstName = dto.FirstName,
                        LastName = dto.LastName,
                        Email = dto.Email,
                        SortOrder = dto.SortOrder
                    });
                }
            }
            if (lease.LeaseOccupants != null)
            {
                var existingOccupants = await _context.LeaseOccupants.Where(x => x.LeaseId == existingLease.Id).ToListAsync();
                _context.LeaseOccupants.RemoveRange(existingOccupants);
                foreach (var dto in lease.LeaseOccupants)
                {
                    _context.LeaseOccupants.Add(new LeaseOccupant
                    {
                        LeaseId = existingLease.Id,
                        FirstName = dto.FirstName ?? string.Empty,
                        LastName = dto.LastName ?? string.Empty,
                        Email = dto.Email,
                        SortOrder = dto.SortOrder
                    });
                }
            }

            if (lease.LeaseDeposits != null)
            {
                var existingDeposits = await _context.LeaseDeposits.Where(x => x.LeaseId == existingLease.Id).ToListAsync();
                _context.LeaseDeposits.RemoveRange(existingDeposits);
                var sortOrder = 0;
                foreach (var dto in lease.LeaseDeposits)
                {
                    _context.LeaseDeposits.Add(new LeaseDeposit
                    {
                        LeaseId = existingLease.Id,
                        OrganizationId = existingLease.OrganizationId,
                        Name = dto.Name,
                        Amount = dto.Amount,
                        DueDate = dto.DueDate,
                        SortOrder = dto.SortOrder,
                        CreatedAt = DateTime.UtcNow
                    });
                    sortOrder++;
                }
            }

            await _context.SaveChangesAsync();

            // Reload lease with new includes for response
            existingLease = await _context.Leases
                .Include(l => l.Unit).ThenInclude(u => u.Property)
                .Include(l => l.TenantLeases).ThenInclude(tl => tl.Tenant)
                .Include(l => l.LeaseFees)
                .Include(l => l.LeaseLandlords)
                .Include(l => l.LeaseDeposits)
                .Include(l => l.Pets)
                .Include(l => l.Parking)
                .Include(l => l.UtilityServiceResponsibilities)
                .Include(l => l.MaintenanceResponsibilities)
                .Include(l => l.LeaseKeys)
                .Include(l => l.LeaseCoSigners)
                .Include(l => l.LeaseAdditionalSigners)
                .Include(l => l.LeaseOccupants)
                .Include(l => l.LeaseAgreement)
                .FirstAsync(l => l.Id == existingLease.Id);

            if (transaction != null) await transaction.CommitAsync();
            return _mapper.Map<LoadLeaseDto>(existingLease);
        }

        public async Task<LoadLeaseDto> CompleteDraft(long leaseId, long organizationId)
        {
            var unitId = await _context.Leases.AsNoTracking()
                .Where(l => l.Id == leaseId && l.OrganizationId == organizationId && l.Unit.Property.OrganizationId == organizationId)
                .Select(l => (long?)l.UnitId).SingleOrDefaultAsync()
                ?? throw new KeyNotFoundException("Lease not found");
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable)
                : null;
            // Lock the unit before reading the lease, in the same order as mode switching.
            if (_context.Database.IsSqlServer())
                await _context.Database.SqlQueryRaw<long>(
                    "SELECT Id AS Value FROM [property].[Units] WITH (UPDLOCK, HOLDLOCK) WHERE Id = {0}", unitId)
                    .SingleOrDefaultAsync();
            var lease = await _context.Leases
                .FirstOrDefaultAsync(l => l.Id == leaseId && l.UnitId == unitId && l.OrganizationId == organizationId && l.Unit.Property.OrganizationId == organizationId)
                ?? throw new KeyNotFoundException("Lease not found");
            var currentMode = await _context.Units.AsNoTracking()
                .Where(u => u.Id == lease.UnitId).Select(u => u.RentalMode).SingleOrDefaultAsync();
            if (currentMode != ERentalMode.LongTerm)
                throw new InvalidOperationException("Long-term leases cannot be completed for short-term units.");
            await ValidateTermAsync(lease.UnitId, lease.Id, lease.StartDate, lease.EndDate);
            var agreement = await _context.LeaseAgreements.FirstOrDefaultAsync(la => la.LeaseId == leaseId);
            if (agreement != null)
                agreement.IsDrafted = false;
            lease.IsActive = true;
            await _context.SaveChangesAsync();
            var reloaded = await _context.Leases
                .Include(l => l.Unit).ThenInclude(u => u.Property)
                .Include(l => l.TenantLeases).ThenInclude(tl => tl.Tenant)
                .Include(l => l.LeaseFees)
                .Include(l => l.LeaseLandlords)
                .Include(l => l.LeaseDeposits)
                .Include(l => l.Pets)
                .Include(l => l.Parking)
                .Include(l => l.UtilityServiceResponsibilities)
                .Include(l => l.MaintenanceResponsibilities)
                .Include(l => l.LeaseKeys)
                .Include(l => l.LeaseCoSigners)
                .Include(l => l.LeaseAdditionalSigners)
                .Include(l => l.LeaseOccupants)
                .Include(l => l.LeaseAgreement)
                .FirstAsync(l => l.Id == leaseId);
            if (transaction != null) await transaction.CommitAsync();
            return _mapper.Map<LoadLeaseDto>(reloaded);
        }

        public async Task<LoadLeaseDto?> UpdateLeaseSignature(
            UpdateLeaseSignatureDto signatureInfo,
            long organizationId,
            CancellationToken cancellationToken)
        {
            var agreement = await _context.LeaseAgreements.FirstOrDefaultAsync(candidate =>
                candidate.LeaseId == signatureInfo.LeaseId &&
                !candidate.Lease.IsDeleted && candidate.Lease.IsActive &&
                candidate.Lease.Unit.Property.OrganizationId == organizationId &&
                candidate.Lease.OrganizationId == organizationId,
                cancellationToken);
            if (agreement == null) return null;

            agreement.SignatureStatus = signatureInfo.SignatureStatus;
            agreement.DocuSignEnvelopeId = signatureInfo.DocuSignEnvelopeId;
            agreement.SignatureSentAt = signatureInfo.SignatureSentAt;
            agreement.SignatureCompletedAt = signatureInfo.SignatureCompletedAt;
            agreement.SignatureExpiresAt = signatureInfo.SignatureExpiresAt;
            if (signatureInfo.LandlordSignedAt.HasValue) agreement.LandlordSignedAt = signatureInfo.LandlordSignedAt;
            if (!string.IsNullOrEmpty(signatureInfo.LandlordSignedBy)) agreement.LandlordSignedBy = signatureInfo.LandlordSignedBy;

            await _context.SaveChangesAsync(cancellationToken);
            var lease = await _context.Leases.AsNoTracking()
                .Include(candidate => candidate.Unit).ThenInclude(unit => unit.Property).ThenInclude(property => property.Landlord)
                .Include(candidate => candidate.LeaseAgreement)
                .Include(candidate => candidate.TenantLeases).ThenInclude(tenantLease => tenantLease.Tenant)
                .Include(candidate => candidate.LeaseFees)
                .FirstOrDefaultAsync(candidate => candidate.Id == signatureInfo.LeaseId &&
                    !candidate.IsDeleted && candidate.IsActive &&
                    candidate.Unit.Property.OrganizationId == organizationId &&
                    candidate.OrganizationId == organizationId,
                    cancellationToken);
            return lease == null ? null : _mapper.Map<LoadLeaseDto>(lease);
        }

        public async Task<string?> PersistSentEnvelopeAsync(long leaseId, long organizationId, string envelopeId,
            DateTime sentAt, DateTime? expiresAt, CancellationToken cancellationToken)
        {
            if (!ESignatureEnvelopeId.IsCanonical(envelopeId)) return null;

            var scoped = _context.LeaseAgreements.Where(candidate =>
                candidate.LeaseId == leaseId && !candidate.Lease.IsDeleted && candidate.Lease.IsActive &&
                candidate.Lease.OrganizationId == organizationId &&
                candidate.Lease.Unit.Property.OrganizationId == organizationId);

            if (_context.Database.IsRelational())
            {
                // A single conditional statement is the compare-and-set. A transaction around a
                // read followed by a write is insufficient on SQLite and allows two contexts to win.
                var affected = await scoped.Where(candidate =>
                        candidate.DocuSignEnvelopeId == null &&
                        candidate.SignatureStatus != ESignatureStatus.Completed &&
                        candidate.SignatureStatus != ESignatureStatus.Declined &&
                        candidate.SignatureStatus != ESignatureStatus.Expired &&
                        candidate.SignatureStatus != ESignatureStatus.Cancelled)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(candidate => candidate.SignatureStatus, ESignatureStatus.Sent)
                        .SetProperty(candidate => candidate.DocuSignEnvelopeId, envelopeId)
                        .SetProperty(candidate => candidate.SignatureSentAt, sentAt)
                        .SetProperty(candidate => candidate.SignatureExpiresAt, expiresAt), cancellationToken);
                if (affected is < 0 or > 1)
                    throw new DbUpdateException("Envelope persistence updated an unexpected number of agreements.");
            }
            else
            {
                // EF's in-memory provider has no ExecuteUpdate; preserve the same compare-and-set
                // contract for unit tests (real concurrency is covered against SQLite).
                var agreement = await scoped.SingleOrDefaultAsync(cancellationToken);
                if (agreement != null && agreement.DocuSignEnvelopeId == null && !IsTerminal(agreement.SignatureStatus))
                {
                    agreement.SignatureStatus = ESignatureStatus.Sent;
                    agreement.DocuSignEnvelopeId = envelopeId;
                    agreement.SignatureSentAt = sentAt;
                    agreement.SignatureExpiresAt = expiresAt;
                    if (await _context.SaveChangesAsync(cancellationToken) != 1)
                        throw new DbUpdateException("Envelope persistence did not update exactly one agreement.");
                }
            }

            var readback = await scoped.AsNoTracking()
                .Select(candidate => new { candidate.DocuSignEnvelopeId, candidate.SignatureStatus })
                .SingleOrDefaultAsync(cancellationToken);
            return readback != null && string.Equals(readback.DocuSignEnvelopeId, envelopeId, StringComparison.Ordinal)
                ? readback.DocuSignEnvelopeId
                : null;
        }

        public async Task<bool> PersistCancelledEnvelopeAsync(long leaseId, long organizationId, string envelopeId,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(envelopeId)) return false;
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                : null;
            try
            {
                var agreement = await _context.LeaseAgreements.SingleOrDefaultAsync(candidate =>
                    candidate.LeaseId == leaseId && !candidate.Lease.IsDeleted && candidate.Lease.IsActive &&
                    candidate.Lease.OrganizationId == organizationId &&
                    candidate.Lease.Unit.Property.OrganizationId == organizationId &&
                    candidate.DocuSignEnvelopeId == envelopeId, cancellationToken);
                if (agreement == null || IsTerminal(agreement.SignatureStatus)) return false;
                agreement.SignatureStatus = ESignatureStatus.Cancelled;
                if (await _context.SaveChangesAsync(cancellationToken) != 1)
                    throw new DbUpdateException("Cancellation did not update exactly one agreement.");
                if (transaction != null) await transaction.CommitAsync(cancellationToken);
                return true;
            }
            catch
            {
                if (transaction != null) await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        public async Task<SignatureSyncApplyResult?> ApplySignatureSyncAsync(long leaseId, long organizationId,
            SignatureSyncUpdate update, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(update.EnvelopeId)) return null;
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                : null;
            try
            {
                var agreement = await _context.LeaseAgreements.SingleOrDefaultAsync(candidate =>
                    candidate.LeaseId == leaseId && !candidate.Lease.IsDeleted && candidate.Lease.IsActive &&
                    candidate.Lease.OrganizationId == organizationId &&
                    candidate.Lease.Unit.Property.OrganizationId == organizationId &&
                    candidate.DocuSignEnvelopeId == update.EnvelopeId, cancellationToken);
                if (agreement == null) return null;

                var statusTransitionApplied = CanAdvance(agreement.SignatureStatus, update.Status) &&
                    agreement.SignatureStatus != update.Status;
                if (!statusTransitionApplied && agreement.SignatureStatus != update.Status &&
                    IsTerminal(agreement.SignatureStatus))
                {
                    if (transaction != null) await transaction.CommitAsync(cancellationToken);
                    return new SignatureSyncApplyResult(false,
                        agreement.SignatureStatus ?? ESignatureStatus.NotSent,
                        agreement.LandlordSignedAt, 0, false);
                }
                if (statusTransitionApplied)
                    agreement.SignatureStatus = update.Status;
                if (update.Status == ESignatureStatus.Completed && agreement.SignatureStatus == ESignatureStatus.Completed)
                    agreement.SignatureCompletedAt ??= update.CompletedAt;
                if (update.ExpiresAt.HasValue && !agreement.SignatureExpiresAt.HasValue)
                    agreement.SignatureExpiresAt = update.ExpiresAt;
                if (update.LandlordSignedAt.HasValue && !agreement.LandlordSignedAt.HasValue)
                {
                    agreement.LandlordSignedAt = update.LandlordSignedAt;
                    agreement.LandlordSignedBy = update.LandlordSignedBy;
                }
                var documentApplied = !string.IsNullOrWhiteSpace(update.SignedDocumentBlobName) &&
                    string.IsNullOrWhiteSpace(agreement.SignedDocumentBlobName);
                if (documentApplied)
                {
                    agreement.SignedDocumentBlobName = update.SignedDocumentBlobName;
                    agreement.SignedDocumentBlobUrl = update.SignedDocumentBlobUrl;
                }

                var tenantUpdates = 0;
                if (update.SignedRecipients.Count > 0)
                {
                    var links = await _context.TenantLeases.Include(link => link.Tenant).Where(link =>
                        link.LeaseId == leaseId && link.Lease.OrganizationId == organizationId &&
                        link.Lease.Unit.Property.OrganizationId == organizationId &&
                        link.Tenant.OrganizationId == organizationId && !link.Tenant.IsDeleted).ToListAsync(cancellationToken);
                    foreach (var link in links)
                    {
                        if (link.TenantSignedAt.HasValue || string.IsNullOrWhiteSpace(link.Tenant.Email)) continue;
                        var fact = update.SignedRecipients.FirstOrDefault(pair =>
                            string.Equals(pair.Key, link.Tenant.Email, StringComparison.OrdinalIgnoreCase));
                        if (string.IsNullOrEmpty(fact.Key)) continue;
                        link.TenantSignedAt = fact.Value;
                        tenantUpdates++;
                    }
                }

                if (update.Status == ESignatureStatus.Completed && agreement.SignatureCompletedAt is DateTime completedAt)
                    await PromoteSignedApplicantAsync(agreement, organizationId, completedAt,
                        update.SignedRecipients, cancellationToken);

                var changed = _context.ChangeTracker.Entries().Count(entry => entry.State is EntityState.Modified or EntityState.Added);
                if (changed > 0 && await _context.SaveChangesAsync(cancellationToken) != changed)
                    throw new DbUpdateException("Signature synchronization update count did not match.");
                if (transaction != null) await transaction.CommitAsync(cancellationToken);
                return new SignatureSyncApplyResult(changed > 0, agreement.SignatureStatus ?? ESignatureStatus.NotSent,
                    agreement.LandlordSignedAt, tenantUpdates, documentApplied);
            }
            catch
            {
                if (transaction != null) await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        public async Task<LoadLeaseDto> GetLease(long unitId, long? organizationId = null)
        {
            try
            {
                var query = _context.Leases
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.Pets)
                    .Include(l => l.Parking)
                    .Include(l => l.UtilityServiceResponsibilities)
                    .Include(l => l.MaintenanceResponsibilities)
                    .Include(l => l.LeaseKeys)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => l.UnitId == unitId && !l.IsDeleted);

                // Filter by organizationId if provided
                if (organizationId.HasValue)
                {
                    query = query.Where(l => l.OrganizationId == organizationId.Value);
                }

                var lease = await query
                    .Where(candidate => candidate.IsActive && candidate.StartDate.HasValue && candidate.StartDate.Value.Date <= DateTime.Today &&
                        (!candidate.EndDate.HasValue || candidate.EndDate.Value.Date >= DateTime.Today))
                    .OrderBy(candidate => candidate.EndDate.HasValue && candidate.EndDate.Value.Date == DateTime.Today ? 0 : 1)
                    .ThenByDescending(candidate => candidate.StartDate)
                    .FirstOrDefaultAsync();

                return _mapper.Map<LoadLeaseDto>(lease);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving lease with ID {unitId}", unitId);
                throw new Exception($"Error retrieving lease with ID {unitId}", ex);
            }
        }

        public Task<bool> HasLeaseRecordsForUnit(long unitId, long organizationId) =>
            _context.Leases.AnyAsync(l => l.UnitId == unitId && l.OrganizationId == organizationId &&
                l.Unit.Property.OrganizationId == organizationId);

        public async Task<LoadLeaseDto> DeleteLease(long id, long organizationId, DeleteLeaseOptionsDto? options = null)
        {
            options ??= new DeleteLeaseOptionsDto();
            // Keep the lease row and all financial/provider/audit/signature relationships intact.
            // The relational transaction makes optional metadata cleanup and hiding atomic.
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync()
                : null;
            var lease = await _context.Leases
                .Include(l => l.Unit)
                .FirstOrDefaultAsync(l => l.Id == id && !l.IsDeleted &&
                    l.OrganizationId == organizationId && l.Unit.Property.OrganizationId == organizationId)
                ?? throw new KeyNotFoundException($"Lease with ID {id} not found");

            var now = DateTime.UtcNow;
            var pendingApplication = await ApprovedApplicationForLease(id, organizationId).SingleOrDefaultAsync();
            if (pendingApplication != null)
            {
                pendingApplication.ConvertedToLeaseId = null;
                pendingApplication.UpdatedAt = now;
            }
            var handoffs = await _context.LeaseTransitionChecklists
                .Where(checklist => checklist.LeaseId == id && checklist.OrganizationId == organizationId).ToListAsync();
            foreach (var handoff in handoffs) handoff.LeaseId = null;
            if (options.DeleteLeaseDocuments)
            {
                // Document records (including signed lease agreements) and blobs are retained,
                // but are hidden by the existing document soft-delete filters.
                var tenantDocuments = await _context.TenantDocuments
                    .Where(d => d.LeaseId == id && !d.IsDeleted).ToListAsync();
                foreach (var document in tenantDocuments)
                {
                    document.IsDeleted = true;
                    document.DeletedAt = now;
                }
                var files = await _context.Files
                    .Where(f => f.LeaseId == id && !f.IsDeleted).ToListAsync();
                foreach (var file in files)
                {
                    file.IsDeleted = true;
                    file.DeletedAt = now;
                }
            }
            if (options.DeleteChecklists)
            {
                // Checklist items cascade in the database. Photo blobs are not removed.
                var checklists = await _context.Checklists
                    .Where(c => c.LeaseId == id).ToListAsync();
                var checklistIds = checklists.Select(c => c.Id).ToList();
                var counterparts = await _context.Checklists
                    .Where(c => c.CounterpartChecklistId.HasValue && checklistIds.Contains(c.CounterpartChecklistId.Value)
                        && !checklistIds.Contains(c.Id)).ToListAsync();
                foreach (var counterpart in counterparts) counterpart.CounterpartChecklistId = null;
                var reportLinks = await _context.LeaseTransitionChecklists
                    .Where(handoff => handoff.ConditionReportId.HasValue && checklistIds.Contains(handoff.ConditionReportId.Value)).ToListAsync();
                foreach (var handoff in reportLinks) handoff.ConditionReportId = null;
                _context.Checklists.RemoveRange(checklists);
            }
            lease.IsDeleted = true;
            lease.DeletedAt = now;
            lease.IsActive = false;
            lease.AutoRenewLease = false;
            lease.CreateChecklistOnStartDate = false;
            lease.UpdatedAt = now;
            lease.Unit.IsOccupied = await _context.Leases.AnyAsync(other =>
                other.UnitId == lease.UnitId && other.Id != id && !other.IsDeleted && other.IsActive &&
                other.StartDate.HasValue && other.StartDate.Value.Date <= DateTime.Today &&
                (!other.EndDate.HasValue || other.EndDate.Value.Date >= DateTime.Today));
            await _context.SaveChangesAsync();
            if (transaction != null) await transaction.CommitAsync();
            return _mapper.Map<LoadLeaseDto>(lease);
        }

        public async Task<LoadLeaseDto> GetLeaseById(long leaseId, long organizationId)
        {
            try
            {
                var lease = await _context.Leases
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.LeaseLandlords)
                    .Include(l => l.LeaseDeposits)
                    .Include(l => l.Pets)
                    .Include(l => l.Parking)
                    .Include(l => l.UtilityServiceResponsibilities)
                    .Include(l => l.MaintenanceResponsibilities)
                    .Include(l => l.LeaseKeys)
                    .Include(l => l.LeaseCoSigners)
                    .Include(l => l.LeaseAdditionalSigners)
                    .Include(l => l.LeaseOccupants)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => l.Id == leaseId && l.OrganizationId == organizationId &&
                        l.Unit.Property.OrganizationId == organizationId && !l.IsDeleted)
                    .FirstOrDefaultAsync();

                return await MapWithApplicationSignerAsync(lease, organizationId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving lease with ID {leaseId}", leaseId);
                throw new Exception($"Error retrieving lease with ID {leaseId}", ex);
            }
        }

        public async Task<LoadLeaseDto?> GetLeaseById(long leaseId, long organizationId, CancellationToken cancellationToken)
        {
            var lease = await _context.Leases.AsNoTracking()
                .Include(candidate => candidate.Unit).ThenInclude(unit => unit.Property)
                .Include(candidate => candidate.TenantLeases).ThenInclude(tenantLease => tenantLease.Tenant)
                .Include(candidate => candidate.LeaseFees)
                .Include(candidate => candidate.LeaseLandlords)
                .Include(candidate => candidate.LeaseDeposits)
                .Include(candidate => candidate.Pets)
                .Include(candidate => candidate.Parking)
                .Include(candidate => candidate.UtilityServiceResponsibilities)
                .Include(candidate => candidate.MaintenanceResponsibilities)
                .Include(candidate => candidate.LeaseKeys)
                .Include(candidate => candidate.LeaseCoSigners)
                .Include(candidate => candidate.LeaseAdditionalSigners)
                .Include(candidate => candidate.LeaseOccupants)
                .Include(candidate => candidate.LeaseAgreement)
                .FirstOrDefaultAsync(candidate => candidate.Id == leaseId &&
                    !candidate.IsDeleted &&
                    candidate.Unit.Property.OrganizationId == organizationId &&
                    candidate.OrganizationId == organizationId,
                    cancellationToken);
            return await MapWithApplicationSignerAsync(lease, organizationId, cancellationToken);
        }

        public async Task<LoadLeaseDto> SetMoveInReportTemplateCompletedAt(long leaseId, long organizationId)
        {
            var lease = await _context.Leases
                .Include(l => l.Unit)
                    .ThenInclude(u => u.Property)
                .Include(l => l.TenantLeases)
                    .ThenInclude(tl => tl.Tenant)
                .Include(l => l.LeaseFees)
                .Include(l => l.LeaseLandlords)
                .Include(l => l.LeaseDeposits)
                .Include(l => l.Pets)
                .Include(l => l.Parking)
                .Include(l => l.UtilityServiceResponsibilities)
                .Include(l => l.MaintenanceResponsibilities)
                .Include(l => l.LeaseKeys)
                .Include(l => l.LeaseCoSigners)
                .Include(l => l.LeaseAdditionalSigners)
                .Include(l => l.LeaseOccupants)
                .Include(l => l.LeaseAgreement)
                .Where(l => l.Id == leaseId && l.OrganizationId == organizationId &&
                        l.Unit.Property.OrganizationId == organizationId && !l.IsDeleted)
                .FirstOrDefaultAsync();
            if (lease == null)
                throw new Exception($"Lease not found: {leaseId}");
            lease.MoveInReportTemplateCompletedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return _mapper.Map<LoadLeaseDto>(lease);
        }

        public async Task<LeaseConnectInfoDto?> GetLeaseByDocuSignEnvelopeIdAsync(
            string envelopeId,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(envelopeId))
                return null;
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await _context.LeaseAgreements
                .AsNoTracking()
                .Where(agreement =>
                    agreement.DocuSignEnvelopeId == envelopeId &&
                    agreement.Lease.OrganizationId.HasValue &&
                    !agreement.Lease.IsDeleted && agreement.Lease.IsActive &&
                    agreement.Lease.Organization!.IsActive &&
                    !agreement.Lease.Organization.IsDeleted &&
                    agreement.Lease.Unit.Property.OrganizationId == agreement.Lease.OrganizationId)
                .Select(agreement => new
                {
                    agreement.LeaseId,
                    agreement.Lease.OrganizationId,
                    LandlordId = agreement.Lease.Unit.Property.LandlordId,
                    agreement.DocuSignEnvelopeId
                })
                .ToListAsync(cancellationToken);
            var row = rows.SingleOrDefault(candidate =>
                string.Equals(candidate.DocuSignEnvelopeId, envelopeId, StringComparison.Ordinal));
            if (row == null || !row.OrganizationId.HasValue || row.DocuSignEnvelopeId == null)
                return null;
            return new LeaseConnectInfoDto
            {
                LeaseId = row.LeaseId,
                OrganizationId = row.OrganizationId.Value,
                LandlordId = row.LandlordId,
                EnvelopeId = row.DocuSignEnvelopeId
            };
        }

        public async Task<DocuSignConnectApplyResult> ApplyDocuSignConnectUpdateAsync(
            LeaseConnectInfoDto mapping,
            DocuSignConnectUpdate update,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(mapping.EnvelopeId, update.EnvelopeId, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Envelope mapping does not match.");

            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                : null;
            try
            {
                var candidates = await _context.LeaseAgreements
                    .Where(agreement =>
                        agreement.LeaseId == mapping.LeaseId &&
                        agreement.Lease.OrganizationId == mapping.OrganizationId &&
                        agreement.Lease.Unit.Property.OrganizationId == mapping.OrganizationId &&
                        !agreement.Lease.IsDeleted && agreement.Lease.IsActive &&
                        agreement.Lease.Organization!.IsActive &&
                        !agreement.Lease.Organization.IsDeleted &&
                        agreement.DocuSignEnvelopeId == mapping.EnvelopeId)
                    .ToListAsync(cancellationToken);
                var agreement = candidates.SingleOrDefault(candidate =>
                    string.Equals(candidate.DocuSignEnvelopeId, mapping.EnvelopeId, StringComparison.Ordinal));
                if (agreement == null)
                    throw new UnauthorizedAccessException("Envelope mapping is no longer authorized.");

                var changedEntries = 0;
                var statusTransitionApplied = CanAdvance(agreement.SignatureStatus, update.Status) &&
                    agreement.SignatureStatus != update.Status;
                if (!statusTransitionApplied && agreement.SignatureStatus != update.Status &&
                    IsTerminal(agreement.SignatureStatus))
                {
                    if (transaction != null) await transaction.CommitAsync(cancellationToken);
                    return new DocuSignConnectApplyResult(
                        false,
                        0,
                        agreement.SignatureStatus,
                        agreement.SignatureCompletedAt);
                }
                if (statusTransitionApplied)
                {
                    agreement.SignatureStatus = update.Status;
                    changedEntries++;
                }
                if (update.Status == ESignatureStatus.Completed && agreement.SignatureStatus == ESignatureStatus.Completed &&
                    agreement.SignatureCompletedAt == null && (update.CompletedAt ?? update.EventOccurredAt) is DateTime completedDate)
                {
                    // Fill missing provider evidence without changing a recorded completion time.
                    agreement.SignatureCompletedAt = completedDate;
                    if (!statusTransitionApplied) changedEntries++;
                }

                var tenantUpdates = 0;
                if (update.SignedRecipients.Count > 0)
                {
                    var tenantLeases = await _context.TenantLeases
                        .Include(link => link.Tenant)
                        .Where(link =>
                            link.LeaseId == mapping.LeaseId &&
                            link.Lease.OrganizationId == mapping.OrganizationId &&
                            link.Lease.Unit.Property.OrganizationId == mapping.OrganizationId &&
                            !link.Lease.IsDeleted && link.Lease.IsActive &&
                            link.Tenant.OrganizationId == mapping.OrganizationId &&
                            !link.Tenant.IsDeleted)
                        .ToListAsync(cancellationToken);
                    foreach (var link in tenantLeases)
                    {
                        if (link.TenantSignedAt.HasValue || string.IsNullOrWhiteSpace(link.Tenant.Email))
                            continue;
                        var signedRecipient = update.SignedRecipients.FirstOrDefault(pair =>
                            string.Equals(pair.Key, link.Tenant.Email, StringComparison.OrdinalIgnoreCase));
                        if (string.IsNullOrEmpty(signedRecipient.Key))
                            continue;
                        link.TenantSignedAt = signedRecipient.Value;
                        tenantUpdates++;
                        changedEntries++;
                    }
                }

                if (update.Status == ESignatureStatus.Completed && agreement.SignatureCompletedAt is DateTime completedAt)
                {
                    var changesBeforeHandoff = _context.ChangeTracker.Entries().Count(entry =>
                        entry.State is EntityState.Modified or EntityState.Added);
                    await PromoteSignedApplicantAsync(agreement, mapping.OrganizationId, completedAt,
                        update.SignedRecipients, cancellationToken);
                    changedEntries += _context.ChangeTracker.Entries().Count(entry =>
                        entry.State is EntityState.Modified or EntityState.Added) - changesBeforeHandoff;
                }

                if (changedEntries > 0)
                {
                    var saved = await _context.SaveChangesAsync(cancellationToken);
                    if (saved != changedEntries)
                        throw new DbUpdateException("DocuSign Connect update count did not match.");
                }
                if (transaction != null)
                    await transaction.CommitAsync(cancellationToken);
                return new DocuSignConnectApplyResult(
                    changedEntries > 0,
                    tenantUpdates,
                    agreement.SignatureStatus,
                    agreement.SignatureCompletedAt);
            }
            catch
            {
                if (transaction != null)
                    await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        private static bool CanAdvance(ESignatureStatus? current, ESignatureStatus incoming)
        {
            return Rank(incoming) >= Rank(current ?? ESignatureStatus.NotSent);
        }

        private static bool IsTerminal(ESignatureStatus? status) =>
            status is ESignatureStatus.Completed or ESignatureStatus.Declined or ESignatureStatus.Expired or ESignatureStatus.Cancelled;

        private static int Rank(ESignatureStatus status) => status switch
        {
            ESignatureStatus.NotSent => 0,
            ESignatureStatus.Sent => 1,
            ESignatureStatus.InProgress => 2,
            ESignatureStatus.PartiallySigned => 3,
            // Terminal precedence deliberately favors the successful contract outcome. If
            // contradictory authenticated terminal events race, every arrival order converges:
            // Completed > Declined (explicit signer action) > Cancelled (sender action) >
            // Expired (passage of time). Nonterminal observations remain below all four.
            ESignatureStatus.Expired => 4,
            ESignatureStatus.Cancelled => 5,
            ESignatureStatus.Declined => 6,
            ESignatureStatus.Completed => 7,
            _ => 0
        };

        public async Task<List<LoadLeaseDto>> GetLeasesEndingOnOrBeforeForAutoRenew(DateTime date)
        {
            var cutOff = date.Date;
            var monthToMonthCutOff = cutOff.AddDays(15);
            var leases = await _context.Leases
                .AsNoTracking()
                .Where(l => l.IsActive && l.EndDate.HasValue && l.AutoRenewLease && l.OrganizationId != null &&
                    (l.LeaseLength == -1
                        ? l.EndDate.Value.Date <= monthToMonthCutOff
                        : l.EndDate.Value.Date <= cutOff))
                .Select(l => new LoadLeaseDto
                {
                    Id = l.Id,
                    OrganizationId = l.OrganizationId
                })
                .ToListAsync();
            return leases;
        }

        public async Task<List<LoadLeaseDto>> GetLeasesDueForStartDateChecklist(DateTime date)
        {
            var cutOff = date.Date;
            return await _context.Leases
                .AsNoTracking()
                .Where(l => l.IsActive && !l.IsDeleted &&
                    l.CreateChecklistOnStartDate &&
                    l.StartDate.HasValue && l.StartDate.Value.Date <= cutOff &&
                    l.OrganizationId.HasValue &&
                    !_context.LeaseTransitionChecklists.Any(handoff =>
                        handoff.OrganizationId == l.OrganizationId.Value && handoff.LeaseId == l.Id &&
                        handoff.Phase == ELeaseTransitionPhase.MoveIn && handoff.ConditionReportId.HasValue))
                .Select(l => new LoadLeaseDto
                {
                    Id = l.Id,
                    Name = l.Name,
                    StartDate = l.StartDate,
                    OrganizationId = l.OrganizationId,
                    UnitId = l.UnitId,
                    UnitName = l.Unit.Name,
                    PropertyId = l.Unit.PropertyId,
                    PropertyName = l.Unit.Property.Name,
                    LandlordId = l.Unit.Property.LandlordId,
                    CreateChecklistOnStartDate = l.CreateChecklistOnStartDate
                })
                .ToListAsync();
        }

        public async Task<bool> ExtendMonthToMonthLeaseEndDateAsync(
            long leaseId,
            long organizationId,
            DateTime expectedEndDate,
            DateTime newEndDate)
        {
            var expected = expectedEndDate.Date;
            var next = newEndDate.Date;
            // Serialize against competing creates and mode changes.
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable)
                : null;
            if (_context.Database.IsSqlServer())
                await _context.Database.SqlQueryRaw<long>(
                    "SELECT Id AS Value FROM [property].[Units] WITH (UPDLOCK, HOLDLOCK) WHERE Id = (SELECT UnitId FROM [lease].[Leases] WHERE Id = {0})", leaseId)
                    .SingleOrDefaultAsync();
            var source = await _context.Leases.AsNoTracking().FirstOrDefaultAsync(l =>
                l.Id == leaseId && l.OrganizationId == organizationId && !l.IsDeleted &&
                l.Unit.RentalMode == ERentalMode.LongTerm &&
                l.IsActive && l.AutoRenewLease && l.LeaseLength == -1 &&
                l.EndDate.HasValue && l.EndDate.Value.Date == expected);
            if (source == null || next <= expected || await _context.Leases.AsNoTracking().AnyAsync(other =>
                other.UnitId == source.UnitId && other.Id != leaseId && !other.IsDeleted && other.IsActive &&
                (other.LeaseAgreement == null || other.LeaseAgreement.IsDrafted != true) &&
                (!other.EndDate.HasValue || other.EndDate.Value.Date > expected) &&
                (!other.StartDate.HasValue || other.StartDate.Value.Date < next)))
                return false;

            if (_context.Database.IsRelational())
            {
                var updated = await _context.Leases
                    .Where(l => l.Id == leaseId &&
                        l.OrganizationId == organizationId &&
                        l.Unit.RentalMode == ERentalMode.LongTerm &&
                        l.IsActive &&
                        l.AutoRenewLease &&
                        l.LeaseLength == -1 &&
                        l.EndDate.HasValue &&
                        l.EndDate.Value.Date == expected)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(l => l.EndDate, next));
                if (transaction != null) await transaction.CommitAsync();
                return updated == 1;
            }

            var lease = await _context.Leases.FirstOrDefaultAsync(l =>
                l.Id == leaseId &&
                l.OrganizationId == organizationId &&
                l.Unit.RentalMode == ERentalMode.LongTerm &&
                l.IsActive &&
                l.AutoRenewLease &&
                l.LeaseLength == -1 &&
                l.EndDate.HasValue &&
                l.EndDate.Value.Date == expected);
            if (lease == null) return false;

            lease.EndDate = next;
            await _context.SaveChangesAsync();
            return true;
        }

        public async Task<bool> RenewFixedTermLeaseAsync(long leaseId, long organizationId, DateTime expectedEndDate, UpdateLeaseDto renewal)
        {
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable)
                : null;
            // Hold a write-intent lock on the unit while checking for bookings and inserting.
            // Concurrent creators still use serializable interval checks in AddLease.
            if (_context.Database.IsSqlServer())
                await _context.Database.SqlQueryRaw<long>(
                    "SELECT Id AS Value FROM [property].[Units] WITH (UPDLOCK, HOLDLOCK) WHERE Id = {0}", renewal.UnitId)
                    .SingleOrDefaultAsync();

            var source = await _context.Leases.AsNoTracking().FirstOrDefaultAsync(l =>
                l.Id == leaseId && l.UnitId == renewal.UnitId && l.OrganizationId == organizationId &&
                l.Unit.Property.OrganizationId == organizationId && l.Unit.RentalMode == ERentalMode.LongTerm && !l.IsDeleted && l.IsActive &&
                l.AutoRenewLease == true && l.LeaseLength != -1 && l.EndDate.HasValue &&
                l.EndDate.Value.Date == expectedEndDate.Date);
            if (source == null || !renewal.StartDate.HasValue || !renewal.EndDate.HasValue ||
                renewal.StartDate.Value.Date != expectedEndDate.Date.AddDays(1))
                return false;

            // Skip any booked future contract, not just overlaps with this renewal period.
            // The check must happen under the same transaction as the writes.
            var booked = await _context.Leases.AsNoTracking().AnyAsync(l =>
                l.UnitId == renewal.UnitId && l.Id != leaseId && !l.IsDeleted && l.IsActive &&
                (l.LeaseAgreement == null || l.LeaseAgreement.IsDrafted != true) &&
                (!l.EndDate.HasValue || l.EndDate.Value.Date > expectedEndDate.Date));
            if (booked) return false;

            renewal.IsDrafted = false; // A renewal must reserve its dates; never save it as a draft.
            var created = await AddLease(renewal, organizationId);
            await CopyLeaseRelatedEntitiesToNewLeaseAsync(leaseId, created.Id);
            await EndLease(leaseId);
            if (transaction != null) await transaction.CommitAsync();
            return true;
        }

        public async Task CopyLeaseRelatedEntitiesToNewLeaseAsync(long sourceLeaseId, long newLeaseId)
        {
            var source = await _context.Leases
                .Include(l => l.LeaseDeposits)
                .Include(l => l.LeaseLandlords)
                .Include(l => l.LeaseCoSigners)
                .Include(l => l.LeaseAdditionalSigners)
                .Include(l => l.LeaseOccupants)
                .Include(l => l.Pets)
                .Include(l => l.Parking)
                .Include(l => l.LeaseKeys)
                .Include(l => l.UtilityServiceResponsibilities)
                .Include(l => l.MaintenanceResponsibilities)
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == sourceLeaseId);
            if (source == null) return;

            var orgId = source.OrganizationId;

            // Remove default utility and maintenance created by AddLease so we can replace with source lease data
            var existingUtilities = await _context.UtilityServiceResponsibilities.Where(u => u.LeaseId == newLeaseId).ToListAsync();
            var existingMaintenance = await _context.MaintenanceResponsibilities.Where(m => m.LeaseId == newLeaseId).ToListAsync();
            _context.UtilityServiceResponsibilities.RemoveRange(existingUtilities);
            _context.MaintenanceResponsibilities.RemoveRange(existingMaintenance);
            await _context.SaveChangesAsync();

            // LeaseFees are created by AddLease when dto.Fees is passed; do not duplicate here
            if (source.LeaseDeposits != null && source.LeaseDeposits.Any())
            {
                var newDeposits = source.LeaseDeposits.Select(d => new LeaseDeposit
                {
                    LeaseId = newLeaseId,
                    OrganizationId = orgId,
                    Name = d.Name,
                    Amount = d.Amount,
                    DueDate = d.DueDate,
                    SortOrder = d.SortOrder,
                    CreatedAt = DateTime.UtcNow
                }).ToList();
                await _context.LeaseDeposits.AddRangeAsync(newDeposits);
            }
            if (source.LeaseLandlords != null && source.LeaseLandlords.Any())
            {
                var newLandlords = source.LeaseLandlords.Select(l => new LeaseLandlord
                {
                    LeaseId = newLeaseId,
                    EntityType = l.EntityType ?? "Individual",
                    FirstName = l.FirstName,
                    LastName = l.LastName,
                    CompanyName = l.CompanyName,
                    Email = l.Email,
                    Phone = l.Phone,
                    StreetAddress = l.StreetAddress,
                    Unit = l.Unit,
                    City = l.City,
                    State = l.State,
                    ZipCode = l.ZipCode,
                    SortOrder = l.SortOrder
                }).ToList();
                await _context.LeaseLandlords.AddRangeAsync(newLandlords);
            }
            if (source.LeaseCoSigners != null && source.LeaseCoSigners.Any())
            {
                var newCoSigners = source.LeaseCoSigners.Select(c => new LeaseCoSigner
                {
                    LeaseId = newLeaseId,
                    FirstName = c.FirstName ?? string.Empty,
                    LastName = c.LastName ?? string.Empty,
                    Email = c.Email ?? string.Empty,
                    SortOrder = c.SortOrder
                }).ToList();
                await _context.LeaseCoSigners.AddRangeAsync(newCoSigners);
            }
            if (source.LeaseAdditionalSigners != null && source.LeaseAdditionalSigners.Any())
            {
                var newAdditional = source.LeaseAdditionalSigners.Select(a => new LeaseAdditionalSigner
                {
                    LeaseId = newLeaseId,
                    FirstName = a.FirstName ?? string.Empty,
                    LastName = a.LastName ?? string.Empty,
                    Email = a.Email ?? string.Empty,
                    SortOrder = a.SortOrder
                }).ToList();
                await _context.LeaseAdditionalSigners.AddRangeAsync(newAdditional);
            }
            if (source.LeaseOccupants != null && source.LeaseOccupants.Any())
            {
                var newOccupants = source.LeaseOccupants.Select(o => new LeaseOccupant
                {
                    LeaseId = newLeaseId,
                    FirstName = o.FirstName ?? string.Empty,
                    LastName = o.LastName ?? string.Empty,
                    Email = o.Email,
                    SortOrder = o.SortOrder
                }).ToList();
                await _context.LeaseOccupants.AddRangeAsync(newOccupants);
            }
            if (source.Pets != null && source.Pets.Any())
            {
                var newPets = source.Pets.Select(p => new Pet
                {
                    LeaseId = newLeaseId,
                    OrganizationId = orgId,
                    Type = p.Type ?? string.Empty,
                    Breed = p.Breed,
                    Weight = p.Weight,
                    Age = p.Age,
                    CreatedAt = DateTime.UtcNow
                }).ToList();
                await _context.Pets.AddRangeAsync(newPets);
            }
            if (source.Parking != null)
            {
                await _context.Parking.AddAsync(new Parking
                {
                    LeaseId = newLeaseId,
                    OrganizationId = orgId,
                    IncludeParkingRules = source.Parking.IncludeParkingRules,
                    ParkingTypes = source.Parking.ParkingTypes,
                    CustomRules = source.Parking.CustomRules,
                    CreatedAt = DateTime.UtcNow
                });
            }
            if (source.LeaseKeys != null && source.LeaseKeys.Any())
            {
                var newKeys = source.LeaseKeys.Select(k => new LeaseKey
                {
                    LeaseId = newLeaseId,
                    OrganizationId = orgId,
                    KeyType = k.KeyType ?? "Property",
                    Copies = k.Copies
                }).ToList();
                await _context.LeaseKeys.AddRangeAsync(newKeys);
            }
            if (source.UtilityServiceResponsibilities != null && source.UtilityServiceResponsibilities.Any())
            {
                var newUtils = source.UtilityServiceResponsibilities.Select(u => new UtilityServiceResponsibility
                {
                    LeaseId = newLeaseId,
                    OrganizationId = orgId,
                    Name = u.Name ?? string.Empty,
                    Responsibility = u.Responsibility ?? "Tenant",
                    IsRequired = u.IsRequired
                }).ToList();
                await _context.UtilityServiceResponsibilities.AddRangeAsync(newUtils);
            }
            if (source.MaintenanceResponsibilities != null && source.MaintenanceResponsibilities.Any())
            {
                var newMaint = source.MaintenanceResponsibilities.Select(m => new MaintenanceResponsibility
                {
                    LeaseId = newLeaseId,
                    OrganizationId = orgId,
                    Name = m.Name ?? string.Empty,
                    Responsibility = m.Responsibility ?? "Landlord",
                    Description = m.Description
                }).ToList();
                await _context.MaintenanceResponsibilities.AddRangeAsync(newMaint);
            }
            await _context.SaveChangesAsync();
            _logger.LogInformation("Copied related entities from lease {SourceId} to new lease {NewId}", sourceLeaseId, newLeaseId);
        }

        public async Task<List<LoadLeaseDto>> GetLeasesByLandlordId(long landlordId, bool isActive = true)
        {
            try
            {
                var leases = new List<Lease>();

                if (isActive)
                {
                    leases = await _context.Leases
                            .AsNoTracking()
                            .Include(l => l.Unit)
                                .ThenInclude(u => u.Property)
                                    .ThenInclude(p => p.Images)
                            .Include(l => l.TenantLeases)
                                .ThenInclude(tl => tl.Tenant)
                            .Include(l => l.LeaseFees)
                            .Include(l => l.LeaseAgreement)
                            .Where(l => l.Unit.Property.LandlordId == landlordId && !l.IsDeleted &&
                                        !l.Unit.Property.IsDeleted &&
                                        l.IsActive)
                            .ToListAsync();

                    return _mapper.Map<List<LoadLeaseDto>>(leases);
                }

                leases = await _context.Leases
                    .AsNoTracking()
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                            .ThenInclude(p => p.Images)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => l.Unit.Property.LandlordId == landlordId && !l.IsDeleted &&
                                !l.Unit.Property.IsDeleted)
                    .ToListAsync();

                return _mapper.Map<List<LoadLeaseDto>>(leases);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving leases for landlord with ID {landlordId}", landlordId);
                throw new Exception($"Error retrieving leases for landlord with ID {landlordId}", ex);
            }
        }

        public async Task<List<LoadLeaseDto>> GetLeasesByOrganizationId(long organizationId, bool isActive = true)
        {
            try
            {
                var query = _context.Leases
                    .AsNoTracking()
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                            .ThenInclude(p => p.Images)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => l.OrganizationId == organizationId && l.Unit.Property.OrganizationId == organizationId &&
                                !l.IsDeleted && !l.Unit.Property.IsDeleted);

                if (isActive)
                {
                    // Active leases: IsActive = true (includes leases that haven't started yet)
                    query = query.Where(l => l.IsActive);
                }

                var leases = await query.ToListAsync();
                return _mapper.Map<List<LoadLeaseDto>>(leases);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving leases for organization {organizationId}", organizationId);
                throw new Exception($"Error retrieving leases for organization {organizationId}", ex);
            }
        }

        public async Task<List<LoadLeaseDto>> GetLeasesForRentCalculationAsync(long organizationId)
        {
            try
            {
                return await _context.Leases
                    .AsNoTracking()
                    .Where(l => l.OrganizationId == organizationId && !l.IsDeleted && l.IsActive &&
                                !_context.LeaseAgreements.Any(la => la.LeaseId == l.Id && la.IsDrafted == true))
                    .Select(l => new LoadLeaseDto
                    {
                        Id = l.Id,
                        IsActive = l.IsActive,
                        RentAmount = l.RentAmount,
                        StartDate = l.StartDate,
                        EndDate = l.EndDate,
                        RentFrequency = l.RentFrequency
                    })
                    .ToListAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving leases for rent calculation, organization {OrganizationId}", organizationId);
                throw new Exception($"Error retrieving leases for rent calculation, organization {organizationId}", ex);
            }
        }

        // Fetch only leases overlapping the displayed window; avoid images, agreements and fee graphs.
        public Task<List<LoadLeaseDto>> GetLeasesForCalendarAsync(long propertyId, DateTime startDate, DateTime endDate) =>
            _context.Leases.AsNoTracking()
                .Where(l => l.Unit.PropertyId == propertyId && !l.IsDeleted && !l.Unit.Property.IsDeleted &&
                    (l.LeaseAgreement == null || l.LeaseAgreement.IsDrafted != true) &&
                    (!l.EndDate.HasValue || l.EndDate.Value.Date >= startDate.Date) &&
                    (!l.StartDate.HasValue || l.StartDate.Value.Date <= endDate.Date))
                .Select(l => new LoadLeaseDto
                {
                    Id = l.Id,
                    PropertyId = l.Unit.PropertyId,
                    UnitId = l.UnitId,
                    StartDate = l.StartDate,
                    EndDate = l.EndDate,
                    IsActive = l.IsActive,
                    RentAmount = l.RentAmount,
                    RentDueDay = l.RentDueDay,
                    Tenants = l.TenantLeases.Select(tl => new LoadTenantDto
                    {
                        Firstname = tl.Tenant.Firstname,
                        Lastname = tl.Tenant.Lastname
                    }).ToList()
                }).ToListAsync();

        public async Task<List<LoadLeaseDto>> GetLeasesByPropertyId(long propertyId, bool isActive = true, long? organizationId = null)
        {
            try
            {
                var query = _context.Leases
                    .AsNoTracking()
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                            .ThenInclude(p => p.Images)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => l.Unit.PropertyId == propertyId &&
                                !l.IsDeleted && !l.Unit.Property.IsDeleted);

                // Filter by organizationId if provided
                if (organizationId.HasValue)
                {
                    query = query.Where(l => l.OrganizationId == organizationId.Value && l.Unit.Property.OrganizationId == organizationId.Value);
                }

                if (isActive)
                {
                    // Active leases: IsActive = true (includes leases that haven't started yet)
                    query = query.Where(l => l.IsActive);
                }

                var leases = await query
                    .OrderByDescending(l => l.StartDate)
                    .ToListAsync();

                return _mapper.Map<List<LoadLeaseDto>>(leases);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving leases for property with ID {PropertyId}", propertyId);
                throw new Exception($"Error retrieving leases for property with ID {propertyId}", ex);
            }
        }


        public async Task<LoadLeaseDto> GetActiveLease(long propertyId, long? organizationId = null)
        {
            try
            {
                var query = _context.Leases
                    .AsNoTracking()
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => l.Unit.PropertyId == propertyId &&
                                !l.IsDeleted && l.IsActive && l.StartDate.HasValue && l.StartDate.Value.Date <= DateTime.Today &&
                                (!l.EndDate.HasValue || l.EndDate.Value.Date >= DateTime.Today) &&
                                (l.LeaseAgreement == null || l.LeaseAgreement.IsDrafted != true) &&
                                !l.Unit.Property.IsDeleted);

                // Filter by organizationId if provided
                if (organizationId.HasValue)
                {
                    query = query.Where(l => l.OrganizationId == organizationId.Value && l.Unit.Property.OrganizationId == organizationId.Value);
                }

                var lease = await query
                    .OrderBy(l => l.EndDate.HasValue && l.EndDate.Value.Date == DateTime.Today ? 0 : 1)
                    .ThenByDescending(l => l.StartDate)
                    .FirstOrDefaultAsync();

                return _mapper.Map<LoadLeaseDto>(lease);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving active lease for property with ID {propertyId}", propertyId);
                throw new Exception($"Error retrieving active lease for property with ID {propertyId}", ex);
            }
        }

        public async Task<List<LoadLeaseDto>> GetLeasesByTenantUserId(long tenantUserId)
        {
            try
            {
                var leases = await _context.Leases
                    .AsNoTracking()
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                            .ThenInclude(p => p.Landlord)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => !l.IsDeleted && l.OrganizationId != null &&
                                !l.Unit.Property.IsDeleted &&
                                l.Unit.Property.OrganizationId == l.OrganizationId &&
                                l.Unit.Property.Organization != null &&
                                l.Unit.Property.Organization.IsActive && !l.Unit.Property.Organization.IsDeleted &&
                                l.TenantLeases.Any(tl => tl.Tenant.UserId == tenantUserId &&
                                    !tl.Tenant.IsDeleted && tl.Tenant.OrganizationId == l.OrganizationId))
                    .ToListAsync();

                var leaseDtos = _mapper.Map<List<LoadLeaseDto>>(leases);
                var organizationIds = leaseDtos
                    .Select(l => l.OrganizationId)
                    .Where(id => id.HasValue)
                    .Select(id => id!.Value)
                    .Distinct()
                    .ToList();

                if (organizationIds.Any())
                {
                    var primarySmsNumbers = await _context.OrganizationSmsNumbers
                        .AsNoTracking()
                        .Where(n => organizationIds.Contains(n.OrganizationId) && n.IsActive && n.IsPrimary)
                        .ToDictionaryAsync(n => n.OrganizationId, n => n.PhoneNumber);

                    foreach (var leaseDto in leaseDtos)
                    {
                        if (leaseDto.OrganizationId.HasValue && primarySmsNumbers.TryGetValue(leaseDto.OrganizationId.Value, out var smsNumber))
                        {
                            leaseDto.LandlordSmsNumber = smsNumber;
                        }
                    }
                }

                return leaseDtos;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving leases for tenant user with ID {tenantUserId}", tenantUserId);
                throw new Exception($"Error retrieving leases for tenant user with ID {tenantUserId}", ex);
            }
        }

        public async Task<int> DeleteLeasesByPropertyId(long propertyId)
        {
            try
            {
                var leases = await _context.Leases
                    .Include(l => l.Unit)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.Deposits)
                    .Include(l => l.TenantLeases)
                    .Where(l => l.Unit.PropertyId == propertyId)
                    .ToListAsync();

                var leaseIds = leases.Select(l => l.Id).ToList();

                // Delete related payments for these leases (must be deleted before leases due to foreign key constraint)
                if (leaseIds.Any())
                {
                    var payments = await _context.Payments
                        .Where(p => leaseIds.Contains(p.LeaseId))
                        .ToListAsync();
                    if (payments.Any())
                    {
                        _context.Payments.RemoveRange(payments);
                        _logger.LogInformation("Deleting {Count} payments for leases in property {PropertyId}", payments.Count, propertyId);
                        await _context.SaveChangesAsync(); // Save payments deletion first
                    }
                }

                // Hard delete all leases for the property (cascade will handle TenantLeases, LeaseFees, and Deposits are included)
                var handoffs = await _context.LeaseTransitionChecklists
                    .Where(checklist => checklist.LeaseId.HasValue && leaseIds.Contains(checklist.LeaseId.Value)).ToListAsync();
                foreach (var handoff in handoffs) handoff.LeaseId = null;
                _context.Leases.RemoveRange(leases);

                await _context.SaveChangesAsync();
                _logger.LogInformation("Deleted {Count} leases for property {PropertyId}", leases.Count, propertyId);
                return leases.Count;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting leases for property {PropertyId}", propertyId);
                throw new Exception("Error deleting leases", ex);
            }
        }

        public async Task<int> DeactivateLeasesByPropertyId(long propertyId)
        {
            try
            {
                var leases = await _context.Leases
                    .Include(l => l.Unit)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => l.Unit.PropertyId == propertyId && l.IsActive && !l.IsDeleted)
                    .ToListAsync();

                int deactivatedCount = 0;
                var now = DateTime.UtcNow;

                foreach (var lease in leases)
                {
                    // Create history entry for each lease
                    var historyEntry = new LeaseHistory
                    {
                        OriginalLeaseId = lease.Id,
                        UnitId = lease.UnitId,
                        StartDate = lease.StartDate ?? DateTime.UtcNow,
                        EndDate = lease.EndDate ?? DateTime.UtcNow.AddYears(1),
                        RentAmount = lease.RentAmount ?? 0m,
                        DepositAmount = lease.DepositAmount ?? 0m,
                        LeaseLength = lease.LeaseLength ?? 0,
                        RentFrequency = lease.RentFrequency ?? "Monthly",
                        RentDueDay = lease.RentDueDay ?? 1,
                        OverdueAmount = lease.OverdueAmount ?? 0m,
                        CustomDateSelected = lease.CustomDateSelected ?? false,
                        ArchivedAt = now,
                        SignatureStatus = lease.LeaseAgreement?.SignatureStatus ?? ESignatureStatus.NotSent,
                        DocuSignEnvelopeId = lease.LeaseAgreement?.DocuSignEnvelopeId,
                        SignatureSentAt = lease.LeaseAgreement?.SignatureSentAt,
                        SignatureCompletedAt = lease.LeaseAgreement?.SignatureCompletedAt,
                        SignatureExpiresAt = lease.LeaseAgreement?.SignatureExpiresAt,
                        LandlordSignature = lease.LeaseAgreement?.LandlordSignature,
                        LandlordSignedAt = lease.LeaseAgreement?.LandlordSignedAt,
                        LandlordSignedBy = lease.LeaseAgreement?.LandlordSignedBy,
                        SignedDocumentBlobName = lease.LeaseAgreement?.SignedDocumentBlobName,
                        SignedDocumentBlobUrl = lease.LeaseAgreement?.SignedDocumentBlobUrl,
                        LeaseTemplateId = lease.LeaseTemplateId,
                        OrganizationId = lease.OrganizationId
                    };

                    await _context.LeaseHistories.AddAsync(historyEntry);

                    // Mark lease as inactive (but not deleted) to preserve payments and expenses
                    lease.IsActive = false;
                    deactivatedCount++;
                }

                if (deactivatedCount > 0)
                {
                    await _context.SaveChangesAsync();
                    _logger.LogInformation("Deactivated {Count} lease(s) for property {PropertyId}", deactivatedCount, propertyId);
                }

                return deactivatedCount;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deactivating leases for property {PropertyId}", propertyId);
                throw new Exception("Error deactivating leases", ex);
            }
        }

        public async Task<LoadLeaseDto> EndLease(long leaseId)
        {
            try
            {
                var lease = await _context.Leases
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseAgreement)
                    .FirstOrDefaultAsync(l => l.Id == leaseId);

                if (lease == null)
                    throw new KeyNotFoundException($"Lease with ID {leaseId} not found");

                // Create history entry
                var historyEntry = new LeaseHistory
                {
                    OriginalLeaseId = lease.Id,
                    UnitId = lease.UnitId,
                    StartDate = lease.StartDate ?? DateTime.UtcNow,
                    EndDate = lease.EndDate ?? DateTime.UtcNow.AddYears(1),
                    RentAmount = lease.RentAmount ?? 0m,
                    DepositAmount = lease.DepositAmount ?? 0m,
                    LeaseLength = lease.LeaseLength ?? 0,
                    RentFrequency = lease.RentFrequency ?? "Monthly",
                    RentDueDay = lease.RentDueDay ?? 1,
                    OverdueAmount = lease.OverdueAmount ?? 0m,
                    CustomDateSelected = lease.CustomDateSelected ?? false,
                    ArchivedAt = DateTime.UtcNow,
                    SignatureStatus = lease.LeaseAgreement?.SignatureStatus ?? ESignatureStatus.NotSent,
                    DocuSignEnvelopeId = lease.LeaseAgreement?.DocuSignEnvelopeId,
                    SignatureSentAt = lease.LeaseAgreement?.SignatureSentAt,
                    SignatureCompletedAt = lease.LeaseAgreement?.SignatureCompletedAt,
                    SignatureExpiresAt = lease.LeaseAgreement?.SignatureExpiresAt,
                    LandlordSignature = lease.LeaseAgreement?.LandlordSignature,
                    LandlordSignedAt = lease.LeaseAgreement?.LandlordSignedAt,
                    LandlordSignedBy = lease.LeaseAgreement?.LandlordSignedBy,
                    SignedDocumentBlobName = lease.LeaseAgreement?.SignedDocumentBlobName,
                    SignedDocumentBlobUrl = lease.LeaseAgreement?.SignedDocumentBlobUrl,
                    LeaseTemplateId = lease.LeaseTemplateId,
                    OrganizationId = lease.OrganizationId
                };

                await _context.LeaseHistories.AddAsync(historyEntry);

                // Mark lease as inactive (but not deleted)
                lease.IsActive = false;

                // Another contract may still occupy this unit.
                if (lease.Unit != null)
                {
                    lease.Unit.IsOccupied = await _context.Leases.AnyAsync(other =>
                        other.UnitId == lease.UnitId && other.Id != leaseId && !other.IsDeleted && other.IsActive &&
                        other.StartDate.HasValue && other.StartDate.Value.Date <= DateTime.Today &&
                        (!other.EndDate.HasValue || other.EndDate.Value.Date >= DateTime.Today));
                }

                // Note: Tenants are NOT deleted - they remain in the Tenants table
                // Their LeaseId reference will still point to this lease

                await _context.SaveChangesAsync();

                return _mapper.Map<LoadLeaseDto>(lease);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error ending lease with ID {LeaseId}", leaseId);
                throw new Exception($"Error ending lease with ID {leaseId}", ex);
            }
        }

        public async Task<LoadLeaseDto> ReopenLease(long leaseId)
        {
            try
            {
                var unitId = await _context.Leases.AsNoTracking()
                    .Where(l => l.Id == leaseId).Select(l => (long?)l.UnitId).SingleOrDefaultAsync()
                    ?? throw new KeyNotFoundException($"Lease with ID {leaseId} not found");
                await using var transaction = _context.Database.IsRelational()
                    ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable)
                    : null;
                // Take the unit lock first, as mode switching does; verify the lease again under the lock.
                if (_context.Database.IsSqlServer())
                    await _context.Database.SqlQueryRaw<long>(
                        "SELECT Id AS Value FROM [property].[Units] WITH (UPDLOCK, HOLDLOCK) WHERE Id = {0}", unitId)
                        .SingleOrDefaultAsync();
                var lease = await _context.Leases
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.LeaseAgreement)
                    .FirstOrDefaultAsync(l => l.Id == leaseId && l.UnitId == unitId);

                if (lease == null)
                    throw new KeyNotFoundException($"Lease with ID {leaseId} not found");

                var currentMode = await _context.Units.AsNoTracking()
                    .Where(u => u.Id == lease.UnitId).Select(u => u.RentalMode).SingleOrDefaultAsync();
                if (currentMode != ERentalMode.LongTerm)
                    throw new InvalidOperationException("Long-term leases cannot be reopened for short-term units.");

                // Mark lease as active again
                lease.IsActive = true;

                await _context.SaveChangesAsync();
                if (transaction != null) await transaction.CommitAsync();
                return _mapper.Map<LoadLeaseDto>(lease);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reopening lease with ID {LeaseId}", leaseId);
                throw new Exception($"Error reopening lease with ID {leaseId}", ex);
            }
        }

        public async Task<List<LoadLeaseDto>> GetLeaseHistoryByOrganizationId(long organizationId)
        {
            try
            {
                // Get lease history entries with their related Unit and Property data
                var leaseHistories = await _context.LeaseHistories
                    .AsNoTracking()
                    .Include(lh => lh.Organization)
                    .Where(lh => lh.OrganizationId == organizationId)
                    .OrderByDescending(lh => lh.ArchivedAt)
                    .ToListAsync();

                var result = new List<LoadLeaseDto>();

                foreach (var history in leaseHistories)
                {
                    // Get Unit and Property data
                    var unit = await _context.Units
                        .AsNoTracking()
                        .Include(u => u.Property)
                            .ThenInclude(p => p.Images)
                        .Include(u => u.Property)
                            .ThenInclude(p => p.Landlord)
                        .FirstOrDefaultAsync(u => u.Id == history.UnitId);

                    if (unit == null || unit.Property == null || unit.Property.IsDeleted)
                        continue;

                    // Get tenants from the original lease via TenantLeases
                    var tenantLeases = await _context.TenantLeases
                        .AsNoTracking()
                        .Include(tl => tl.Tenant)
                            .ThenInclude(t => t.User)
                        .Where(tl => tl.LeaseId == history.OriginalLeaseId && !tl.Tenant.IsDeleted)
                        .ToListAsync();
                    var tenants = tenantLeases.Select(tl => tl.Tenant).ToList();

                    // Map LeaseHistory to LoadLeaseDto manually
                    var leaseDto = new LoadLeaseDto
                    {
                        Id = history.Id, // Use history ID
                        StartDate = history.StartDate,
                        EndDate = history.EndDate,
                        RentAmount = history.RentAmount,
                        DepositAmount = history.DepositAmount,
                        LeaseLength = history.LeaseLength,
                        RentFrequency = history.RentFrequency,
                        RentDueDay = history.RentDueDay,
                        OverdueAmount = history.OverdueAmount,
                        CustomDateSelected = history.CustomDateSelected,
                        IsActive = false, // History entries are always inactive
                        LeaseTemplateId = history.LeaseTemplateId,
                        LeaseAgreement = new Dtos.LeaseAgreement.LoadLeaseAgreementDto
                        {
                            SignatureStatus = history.SignatureStatus,
                            DocuSignEnvelopeId = history.DocuSignEnvelopeId,
                            SignatureSentAt = history.SignatureSentAt,
                            SignatureCompletedAt = history.SignatureCompletedAt,
                            SignatureExpiresAt = history.SignatureExpiresAt,
                            LandlordSignature = history.LandlordSignature,
                            LandlordSignedAt = history.LandlordSignedAt,
                            LandlordSignedBy = history.LandlordSignedBy,
                            SignedDocumentBlobName = history.SignedDocumentBlobName,
                            SignedDocumentBlobUrl = history.SignedDocumentBlobUrl,
                        },
                        // Property and Unit info
                        PropertyId = unit.Property.Id,
                        PropertyName = unit.Property.Name,
                        PropertyType = unit.Property.PropertyType.ToString(),
                        UnitId = unit.Id,
                        UnitName = unit.Name,
                        // Landlord info
                        LandlordName = unit.Property.Landlord != null
                            ? $"{unit.Property.Landlord.FirstName} {unit.Property.Landlord.LastName}".Trim()
                            : string.Empty,
                        LandlordEmail = unit.Property.Landlord != null && !string.IsNullOrEmpty(unit.Property.Landlord.Email)
                            ? unit.Property.Landlord.Email
                            : (!string.IsNullOrEmpty(unit.Property.ContactEmail) ? unit.Property.ContactEmail : string.Empty),
                        LandlordPhone = unit.Property.Landlord != null && !string.IsNullOrEmpty(unit.Property.Landlord.PhoneNumber)
                            ? unit.Property.Landlord.PhoneNumber
                            : (!string.IsNullOrEmpty(unit.Property.ContactPhone) ? unit.Property.ContactPhone : null),
                        PropertyImageUrl = unit.Property.Images != null && unit.Property.Images.Any()
                            ? unit.Property.Images.First().BlobUrl
                            : null,
                        // Tenants
                        Tenants = _mapper.Map<List<LoadTenantDto>>(tenants),
                        // Calculate next due date (though it's not really applicable for history)
                        NextDueDate = Utils.RentCalculator.CalculateNextDueDate(history.StartDate, history.EndDate, history.RentDueDay)
                    };

                    result.Add(leaseDto);
                }

                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving lease history for organization {OrganizationId}", organizationId);
                throw new Exception($"Error retrieving lease history for organization {organizationId}", ex);
            }
        }

        public async Task<bool> RemoveTenantFromLease(long leaseId, long tenantId)
        {
            try
            {
                // Find the TenantLease relationship
                var tenantLease = await _context.TenantLeases
                    .FirstOrDefaultAsync(tl => tl.LeaseId == leaseId && tl.TenantId == tenantId);

                if (tenantLease == null)
                {
                    _logger.LogWarning("TenantLease relationship not found for LeaseId {LeaseId} and TenantId {TenantId}", leaseId, tenantId);
                    return false;
                }

                // Remove the relationship (this does NOT delete the tenant or lease)
                _context.TenantLeases.Remove(tenantLease);
                await _context.SaveChangesAsync();

                _logger.LogInformation("Removed tenant {TenantId} from lease {LeaseId}", tenantId, leaseId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing tenant {TenantId} from lease {LeaseId}", tenantId, leaseId);
                throw new Exception($"Error removing tenant from lease", ex);
            }
        }

        public async Task<bool> AddTenantToLease(long leaseId, long tenantId)
        {
            try
            {
                var alreadyExists = await _context.TenantLeases
                    .AnyAsync(tl => tl.LeaseId == leaseId && tl.TenantId == tenantId);
                if (alreadyExists)
                    return true;

                _context.TenantLeases.Add(new TenantLease
                {
                    LeaseId = leaseId,
                    TenantId = tenantId,
                    CreatedAt = DateTime.UtcNow
                });
                await _context.SaveChangesAsync();
                _logger.LogInformation("Added tenant {TenantId} to lease {LeaseId}", tenantId, leaseId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding tenant {TenantId} to lease {LeaseId}", tenantId, leaseId);
                throw new Exception("Error adding tenant to lease", ex);
            }
        }

        public async Task<LoadLeaseDto?> GetLeaseByIdForAdminAsync(long leaseId)
        {
            try
            {
                var lease = await _context.Leases
                    .AsNoTracking()
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                            .ThenInclude(p => p.Images)
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                            .ThenInclude(p => p.Landlord)
                    .Include(l => l.TenantLeases)
                        .ThenInclude(tl => tl.Tenant)
                    .Include(l => l.LeaseFees)
                    .Include(l => l.LeaseLandlords)
                    .Include(l => l.LeaseDeposits)
                    .Include(l => l.Pets)
                    .Include(l => l.Parking)
                    .Include(l => l.UtilityServiceResponsibilities)
                    .Include(l => l.MaintenanceResponsibilities)
                    .Include(l => l.LeaseKeys)
                    .Include(l => l.LeaseCoSigners)
                    .Include(l => l.LeaseAdditionalSigners)
                    .Include(l => l.LeaseOccupants)
                    .Include(l => l.LeaseAgreement)
                    .Where(l => l.Id == leaseId && !l.IsDeleted)
                    .FirstOrDefaultAsync();

                return lease == null ? null : _mapper.Map<LoadLeaseDto>(lease);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving lease with ID {LeaseId} for admin", leaseId);
                throw new Exception($"Error retrieving lease with ID {leaseId}", ex);
            }
        }

        public async Task<List<AdminLeaseOptionDto>> GetLeasesForAdminListAsync()
        {
            try
            {
                var leases = await _context.Leases
                    .AsNoTracking()
                    .Include(l => l.Unit)
                        .ThenInclude(u => u.Property)
                    .Where(l => l.IsActive && !l.IsDeleted &&
                                !_context.LeaseAgreements.Any(la => la.LeaseId == l.Id && la.IsDrafted == true))
                    .OrderBy(l => l.Unit != null && l.Unit.Property != null ? (l.Unit.Property.Name ?? "") : "")
                    .ThenBy(l => l.Unit != null ? (l.Unit.Name ?? "") : "")
                    .ToListAsync();

                return leases.Select(l =>
                {
                    var propName = l.Unit?.Property?.Name?.Trim() ?? "";
                    var unitName = l.Unit?.Name?.Trim() ?? "";
                    var label = string.IsNullOrEmpty(propName) && string.IsNullOrEmpty(unitName)
                        ? $"Lease #{l.Id}"
                        : string.IsNullOrEmpty(unitName)
                            ? $"{propName} (Lease #{l.Id})"
                            : $"{propName} – {unitName} (Lease #{l.Id})";
                    return new AdminLeaseOptionDto { Id = l.Id, Label = label };
                }).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving leases for admin list");
                throw new Exception("Error retrieving leases for admin list", ex);
            }
        }
    }
}
