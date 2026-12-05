
using brownstone_hub_api.Dtos.Dashboard;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Notification;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Dtos.RentCollection;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Data;
using brownstone_hub_api.Repositories.Leases;
using brownstone_hub_api.Repositories.MaintenanceRequests;
using brownstone_hub_api.Repositories.Payments;
using brownstone_hub_api.Repositories.Properties;
using brownstone_hub_api.Services.NotificationService;
using brownstone_hub_api.Services.PaymentService;
using brownstone_hub_api.Repositories.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using brownstone_hub_api.Utils;

namespace brownstone_hub_api.Services.RentCollectionService
{
    public class RentCollectionService(IPropertyRepository propertyRepository, ILeaseRepository leaseRepository, IPaymentRepository paymentRepository, IPaymentService paymentService, IMaintenanceRequestRepository maintenanceRequestRepository, INotificationService notificationService, DataContext context, IHttpContextAccessor httpContextAccessor, IUserRepository userRepository, ILogger<RentCollectionService> logger) : IRentCollectionService
    {
        private readonly IPropertyRepository _propertyRepository = propertyRepository;
        private readonly ILeaseRepository _leaseRepository = leaseRepository;
        private readonly IPaymentRepository _paymentRepository = paymentRepository;
        private readonly IPaymentService _paymentService = paymentService;
        private readonly IMaintenanceRequestRepository _maintenanceRequestRepository = maintenanceRequestRepository;
        private readonly INotificationService _notificationService = notificationService;
        private readonly DataContext _context = context;
        private readonly IHttpContextAccessor _httpContextAccessor = httpContextAccessor;
        private readonly IUserRepository _userRepository = userRepository;
        private readonly ILogger<RentCollectionService> _logger = logger;
        private static readonly HashSet<string> BalanceCreditingStatuses = new(StringComparer.OrdinalIgnoreCase) { "Completed", "Paid" };
        private static readonly HashSet<string> PaymentIssueStatuses = new(StringComparer.OrdinalIgnoreCase) { "Failed", "Canceled", "Cancelled", "Disputed" };
        private static readonly string[] PostedReceiptStatuses = ["completed", "succeeded", "paid"];

        private long? GetOrganizationIdFromContext()
        {
            if (_httpContextAccessor.HttpContext?.Items.TryGetValue("OrganizationId", out var orgIdObj) == true && orgIdObj is long orgId)
            {
                return orgId;
            }
            return null;
        }

        private async Task<string?> GetCurrentUserTimezone()
        {
            var principal = _httpContextAccessor.HttpContext?.User;
            var userIdValue = principal?.FindFirst("userId")?.Value
                ?? principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

            if (!long.TryParse(userIdValue, out var userId))
                return null;

            var settings = await _userRepository.GetUserSettings(userId);
            return settings?.Timezone;
        }

        public async Task<ServiceResponse<RentCollectionResponseDto>> GetRentCollection(long organizationId, long? propertyId = null, long? leaseId = null, bool lifetime = false, DateTime? month = null)
        {
            try
            {
                var timezone = await GetCurrentUserTimezone();
                var localToday = string.IsNullOrWhiteSpace(timezone)
                    ? DateTime.Today
                    : TimezoneHelper.GetLocalToday(timezone);

                var currentMonth = new DateTime(localToday.Year, localToday.Month, 1);
                var startOfMonth = month ?? currentMonth;
                if (startOfMonth != new DateTime(startOfMonth.Year, startOfMonth.Month, 1)
                    || startOfMonth > currentMonth || startOfMonth < currentMonth.AddMonths(-24))
                    return ServiceResponse<RentCollectionResponseDto>.CreateError("Month must be within the past 24 months", statusCode: 400);
                var historical = startOfMonth < currentMonth;
                var endOfMonth = startOfMonth.AddMonths(1);
                // Historical periods include ended leases; today's collection still excludes them.
                var leases = propertyId.HasValue
                    ? await _leaseRepository.GetLeasesByPropertyId(propertyId.Value, !historical, organizationId)
                    : await _leaseRepository.GetLeasesByOrganizationId(organizationId, !historical);

                // Filter by leaseId if provided
                if (leaseId.HasValue)
                {
                    leases = leases.Where(l => l.Id == leaseId.Value).ToList();
                }

                // Exclude draft leases from all rent/overdue/outstanding calculations
                leases = leases.Where(l => l.LeaseAgreement?.IsDrafted != true).ToList();
                // Include only leases that actually existed in the selected calendar month.
                leases = leases.Where(l => l.StartDate.HasValue && l.EndDate.HasValue
                    && l.StartDate.Value.Date < endOfMonth && l.EndDate.Value.Date >= startOfMonth).ToList();
                if (historical)
                {
                    // Calculator gates on present-day IsActive; overlapping ended leases were
                    // active during this period. These DTOs are scoped to this request only.
                    foreach (var lease in leases) lease.IsActive = true;
                    leases = leases.Where(l => RentCalculator.ExpectedForLease(l, startOfMonth, endOfMonth) > 0m).ToList();
                }
                var activeLeaseIds = leases.Select(l => l.Id).ToHashSet();

                // Settlement state is separate from rent collection. A completed tenant payment can still
                // be held, blocked, reversing, or awaiting reconciliation before money reaches a landlord.
                var settlementPayments = await _context.StripeRentPayments
                    .AsNoTracking()
                    .Where(p => p.OrganizationId == organizationId && activeLeaseIds.Contains(p.LeaseId))
                    .ToListAsync();
                var settlementNow = DateTimeOffset.UtcNow;
                var processingSettlements = settlementPayments.Where(p => p.Status is
                    Models.StripeRentPaymentStatus.Created or Models.StripeRentPaymentStatus.Processing).ToList();
                var heldSettlements = settlementPayments.Where(p => p.Status == Models.StripeRentPaymentStatus.Held
                    && (p.TransferEligibleAt == null || p.TransferEligibleAt > settlementNow)).ToList();
                var availableSettlements = settlementPayments.Where(p =>
                    (p.Status == Models.StripeRentPaymentStatus.Held && p.TransferEligibleAt != null && p.TransferEligibleAt <= settlementNow)
                    || p.Status == Models.StripeRentPaymentStatus.TransferPending).ToList();
                var transferredSettlements = settlementPayments.Where(p => p.Status == Models.StripeRentPaymentStatus.Transferred).ToList();
                var blockedSettlements = settlementPayments.Where(p => p.Status == Models.StripeRentPaymentStatus.Blocked
                    && p.RefundedAmountCents == 0 && p.DisputedAmountCents == 0).ToList();
                var returnedSettlements = settlementPayments.Where(p => p.Status is
                    Models.StripeRentPaymentStatus.ReversalPending or Models.StripeRentPaymentStatus.Reversed
                    || (p.Status == Models.StripeRentPaymentStatus.Blocked
                        && (p.RefundedAmountCents > 0 || p.DisputedAmountCents > 0))).ToList();
                var reconciliationSettlements = settlementPayments.Where(p =>
                    p.Status == Models.StripeRentPaymentStatus.TransferReconciliationPending).ToList();
                var recoveryFailedSettlements = settlementPayments.Where(p =>
                    p.Status == Models.StripeRentPaymentStatus.RecoveryFailed).ToList();
                var reviewSettlements = blockedSettlements.Concat(returnedSettlements)
                    .Concat(reconciliationSettlements).Concat(recoveryFailedSettlements).ToList();


                // 🔹 Total expected baseline (all leases monthly rent, regardless of payments)
                var totalMonthlyRent = leases.Where(l => l.RentAmount.HasValue).Sum(l => l.RentAmount!.Value);

                // Use the same live long-term lease definition as the portfolio rent roll.
                // A future start may contribute proration to ExpectedThisMonth but cannot
                // inflate today's rent roll; select one deterministic lease per unit.
                var liveRentRollLeases = await _context.Leases.AsNoTracking()
                    .Where(LeaseOccupancy.ActiveOn(localToday))
                    .Where(lease => lease.Unit.Property.OrganizationId == organizationId && !lease.Unit.Property.IsDeleted &&
                        (lease.OrganizationId == organizationId || lease.OrganizationId == null) &&
                        lease.Unit.RentalMode == ERentalMode.LongTerm &&
                        (!leaseId.HasValue || lease.Id == leaseId) &&
                        (!propertyId.HasValue || lease.Unit.PropertyId == propertyId))
                    .OrderBy(lease => lease.UnitId)
                    .ThenBy(lease => lease.EndDate.HasValue && lease.EndDate.Value.Date == localToday.Date ? 0 : 1)
                    .ThenByDescending(lease => lease.StartDate).ThenByDescending(lease => lease.Id)
                    .Select(lease => new { lease.Id, lease.UnitId, lease.RentAmount, lease.RentFrequency,
                        PropertyName = lease.Unit.Property.Name, UnitName = lease.Unit.Name })
                    .ToListAsync();
                var liveRentRollByLease = liveRentRollLeases
                    .GroupBy(lease => lease.UnitId)
                    .Select(unit => unit.First()).ToDictionary(lease => lease.Id);
                var currentRentRollByLease = liveRentRollByLease.Values.ToDictionary(
                    lease => lease.Id, lease => RentCalculator.MonthlyEquivalent(lease.RentAmount, lease.RentFrequency));
                var currentRentRoll = currentRentRollByLease.Values.Sum();

                // 🔹 Expected this month (all leases active this month)
                var expectedThisMonth = RentCalculator.TotalExpected(leases, startOfMonth, endOfMonth);

                // 🔹 Get rent-only payments (lifetime scope) for balance/overdue calculation
                var payments = propertyId.HasValue
                    ? await _paymentRepository.GetLifetimeRentPaymentsByPropertyId(propertyId.Value)
                    : await _paymentRepository.GetLifetimeRentPaymentsByOrganizationId(organizationId);

                // Only count payments attached to the active leases in this collection scope.
                payments = payments.Where(p => activeLeaseIds.Contains(p.LeaseId)).ToList();

                // Pre-group payments by LeaseId to avoid O(leases × payments) scans
                var paymentsByLease = payments
                    .GroupBy(p => p.LeaseId)
                    .ToDictionary(g => g.Key, g => g.ToList());
                var rentBalancesByLease = leases.ToDictionary(
                    lease => lease.Id,
                    lease => RentCalculator.GetRentBalance(
                        lease,
                        paymentsByLease.TryGetValue(lease.Id, out var leasePayments) ? leasePayments : [],
                        timezone,
                        historical ? endOfMonth.AddDays(-1) : localToday));

                var feePayments = await _context.Payments
                    .AsNoTracking()
                    .Where(p => activeLeaseIds.Contains(p.LeaseId) && p.FeeId.HasValue)
                    .Select(p => new LoadPaymentDto
                    {
                        Id = p.Id,
                        LeaseId = p.LeaseId,
                        Amount = p.Amount,
                        PaymentDate = p.PaymentDate,
                        Status = p.Status,
                        FeeId = p.FeeId
                    })
                    .ToListAsync();
                var feePaymentsByLease = feePayments
                    .GroupBy(p => p.LeaseId)
                    .ToDictionary(group => group.Key, group => group.ToList());

                // 🔹 Collected lifetime — only finalized payments count as collected.
                var collectedLifetime = payments
                    .Where(p => BalanceCreditingStatuses.Contains(p.Status ?? string.Empty))
                    .Sum(p => p.Amount);

                // 🔹 Collected this month — allocate finalized rent credits oldest-first.
                // A payment received now for an older delinquent installment belongs to that
                // older rent period and must not inflate this month's collection performance.
                var scheduledRentAllocations = leases
                    .SelectMany(lease => RentCalculator.AllocatedPaymentsForPeriod(
                        lease,
                        paymentsByLease.TryGetValue(lease.Id, out var leasePayments) ? leasePayments : [],
                        startOfMonth,
                        endOfMonth))
                    .ToDictionary(allocation => allocation.Key, allocation => allocation.Value);
                var collectedThisMonth = scheduledRentAllocations.Values.Sum();

                // Cash received follows the Finances card's posted-payment-date basis. Keep this
                // query bounded to the requested UTC month: unlike a rent-period allocation, it
                // includes posted deposits and payments for other periods, but excludes refunded
                // or deleted-record rows exactly as the Finances payment feed does.
                var receiptStart = DateTime.SpecifyKind(startOfMonth, DateTimeKind.Utc);
                var receiptEnd = DateTime.SpecifyKind(endOfMonth, DateTimeKind.Utc);
                var cashReceivedQuery = _context.Payments
                    .AsNoTracking()
                    .Where(payment =>
                        (payment.Lease.OrganizationId == null || payment.Lease.OrganizationId == organizationId) &&
                        payment.Lease.Unit.Property.OrganizationId == organizationId &&
                        (payment.OrganizationId == null || payment.OrganizationId == organizationId) &&
                        !payment.Lease.IsDeleted &&
                        !payment.Lease.Unit.Property.IsDeleted &&
                        payment.PaymentDate >= receiptStart &&
                        payment.PaymentDate < receiptEnd &&
                        payment.Status != null &&
                        PostedReceiptStatuses.Contains(payment.Status.ToLower()));

                if (propertyId.HasValue)
                {
                    cashReceivedQuery = cashReceivedQuery.Where(payment => payment.Lease.Unit.PropertyId == propertyId.Value);
                }

                if (leaseId.HasValue)
                {
                    cashReceivedQuery = cashReceivedQuery.Where(payment => payment.LeaseId == leaseId.Value);
                }

                var cashReceipts = await cashReceivedQuery
                    .Select(payment => new
                    {
                        payment.Id, payment.LeaseId, payment.Amount, payment.PaymentDate, payment.FeeId, payment.DepositId,
                        PropertyName = payment.Lease.Unit.Property.Name
                    })
                    .OrderBy(payment => payment.PaymentDate).ThenBy(payment => payment.Id)
                    .ToListAsync();
                var cashReceivedThisMonth = cashReceipts.Sum(payment => payment.Amount);
                var leasesById = leases.ToDictionary(lease => lease.Id);
                var scheduledRentBreakdown = activeLeaseIds.Union(liveRentRollByLease.Keys)
                    .Select(id =>
                    {
                        var lease = leasesById.GetValueOrDefault(id);
                        var rollLease = liveRentRollByLease.GetValueOrDefault(id);
                        return new ScheduledRentBreakdownDto
                        {
                            LeaseId = id,
                            PropertyName = lease?.PropertyName ?? rollLease?.PropertyName ?? string.Empty,
                            UnitName = lease?.UnitName ?? rollLease?.UnitName,
                            CurrentRentRoll = currentRentRollByLease.GetValueOrDefault(id),
                            ScheduledRent = lease == null ? 0m : RentCalculator.ExpectedForLease(lease, startOfMonth, endOfMonth)
                        };
                    })
                    .Where(row => row.CurrentRentRoll != 0m || row.ScheduledRent != 0m)
                    .OrderBy(row => row.PropertyName).ThenBy(row => row.LeaseId)
                    .ToList();
                // Display the same cents as the totals even when proration yields fractions of a cent.
                decimal cumulativeRoll = 0m, cumulativeScheduled = 0m;
                foreach (var row in scheduledRentBreakdown)
                {
                    var previousRoll = Math.Round(cumulativeRoll, 2);
                    var previousScheduled = Math.Round(cumulativeScheduled, 2);
                    cumulativeRoll += row.CurrentRentRoll;
                    cumulativeScheduled += row.ScheduledRent;
                    row.CurrentRentRoll = Math.Round(cumulativeRoll, 2) - previousRoll;
                    row.ScheduledRent = Math.Round(cumulativeScheduled, 2) - previousScheduled;
                }
                var cashReceiptBreakdown = cashReceipts.Select(payment => new CashReceiptBreakdownDto
                {
                    PaymentId = payment.Id,
                    LeaseId = payment.LeaseId,
                    PropertyName = payment.PropertyName ?? string.Empty,
                    PaymentDate = payment.PaymentDate,
                    Amount = payment.Amount,
                    AppliedToScheduledRent = scheduledRentAllocations.GetValueOrDefault(payment.Id),
                    Type = payment.DepositId.HasValue ? "Deposit" : payment.FeeId.HasValue ? "Lease fee" : "Rent"
                }).ToList();
                var scheduledRentAllocationBreakdown = payments
                    .Where(payment => scheduledRentAllocations.ContainsKey(payment.Id))
                    .Select(payment => new ScheduledRentAllocationDto
                    {
                        PaymentId = payment.Id,
                        LeaseId = payment.LeaseId,
                        PropertyName = leasesById[payment.LeaseId].PropertyName ?? string.Empty,
                        PaymentDate = payment.PaymentDate,
                        Amount = scheduledRentAllocations[payment.Id]
                    })
                    .OrderBy(payment => payment.PaymentDate).ThenBy(payment => payment.PaymentId)
                    .ToList();

                // Canonical current installments exclude amounts already moved to overdue.
                var remainingThisMonth = rentBalancesByLease.Values.Sum(balance => balance.CurrentMonthRentDue);

                // 🔹 Outstanding (lifetime full balance due)
                var outstanding = Math.Max(RentCalculator.TotalOutstanding(leases, payments), 0);

                // 🔹 Overdue
                var overdue = rentBalancesByLease.Values.Sum(balance => balance.OverdueAmount);

                // 🔹 Rent records for UI
                var rentRecords = leases.Select(l =>
                {
                    var leasePaymentList = paymentsByLease.TryGetValue(l.Id, out var lp) ? lp : [];
                    var leaseFeePaymentList = feePaymentsByLease.TryGetValue(l.Id, out var fp) ? fp : [];
                    var rentBalance = rentBalancesByLease[l.Id];
                    var periodExpected = historical ? RentCalculator.ExpectedForLease(l, startOfMonth, endOfMonth) : 0m;
                    var periodCollected = historical ? RentCalculator.CollectedForPeriod(l, leasePaymentList, startOfMonth, endOfMonth) : 0m;
                    var periodRemaining = Math.Max(0m, periodExpected - periodCollected);
                    var currentBillingPeriod = startOfMonth == currentMonth
                        ? RentCalculator.GetCurrentBillingPeriodRent(l, leasePaymentList, localToday)
                        : null;

                    // total finalized payments made for this lease (all payments are rent payments)
                    var leasePayments = leasePaymentList
                        .Where(p => BalanceCreditingStatuses.Contains(p.Status ?? string.Empty))
                        .Sum(p => p.Amount);
                    var paymentIssueCount = leasePaymentList.Count(p => PaymentIssueStatuses.Contains(p.Status ?? string.Empty));
                    var processingPayments = leasePaymentList
                        .Where(p => string.Equals(p.Status, "Processing", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    var oldestProcessingPaymentDate = processingPayments.Count > 0 ? processingPayments.Min(p => p.PaymentDate) : (DateTime?)null;
                    var hasLongProcessingPayment = oldestProcessingPaymentDate.HasValue && oldestProcessingPaymentDate.Value <= DateTime.UtcNow.AddDays(-5);
                    var paymentIssueSummary = paymentIssueCount > 0
                        ? $"{paymentIssueCount} failed, canceled, or disputed payment{(paymentIssueCount == 1 ? "" : "s")} need attention"
                        : hasLongProcessingPayment
                            ? "ACH payment has been processing for more than 5 days; review with Stripe before contacting the tenant"
                            : processingPayments.Count > 0
                                ? $"{processingPayments.Count} payment{(processingPayments.Count == 1 ? "" : "s")} processing"
                                : null;

                    // Calculate outstanding for entire lease period (expected - collected)
                    var outstanding = RentCalculator.OutstandingForLease(l, leasePaymentList);

                    return new RentRecordDto
                    {
                        Id = l.Id,
                        Tenants = l.Tenants.ToList(),
                        PropertyName = l.PropertyName,
                        PropertyType = Enum.Parse<Enums.EPropertyType>(l.PropertyType),
                        PropertyId = l.PropertyId,
                        UnitName = l.UnitName,
                        RentAmount = l.RentAmount ?? 0m,
                        CurrentMonthExpected = RentCalculator.ExpectedForLease(l, startOfMonth, endOfMonth),
                        CurrentMonthCollected = RentCalculator.CollectedForPeriod(l, leasePaymentList, startOfMonth, endOfMonth),
                        CurrentBillingPeriodRentDue = currentBillingPeriod?.Due,
                        CurrentBillingPeriod = currentBillingPeriod,
                        NextMonthRent = !historical && leaseId.HasValue
                            ? RentCalculator.GetNextMonthRent(l, leasePaymentList, localToday) : null,
                        DueDate = l.NextDueDate ?? DateTime.UtcNow,
                        LeaseId = l.Id,
                        OverdueAmount = rentBalance.OverdueAmount,
                        RentDue = rentBalance.RentDue,
                        RentDueIsOverdue = rentBalance.IsOverdue,
                        OldestOverdueRentDueDate = rentBalance.OldestOverdueRentDueDate,
                        CurrentMonthRentDue = historical ? periodRemaining : rentBalance.CurrentMonthRentDue,
                        CurrentMonthRentDueDate = rentBalance.CurrentMonthRentDueDate,
                        CurrentMonthRentIsOverdue = !historical && rentBalance.OverdueAmount > rentBalance.PriorPeriodOverdueRent,
                        PaidLateForMonth = RentCalculator.PaidLateForPeriod(l, leasePaymentList, startOfMonth, endOfMonth, localToday),
                        PriorPeriodOverdueRent = rentBalance.PriorPeriodOverdueRent,
                        UnpaidFees = RentCalculator.GetUnpaidFeeBalances(l, leaseFeePaymentList),
                        AmountDueNow = rentBalance.RentDue,
                        CollectedLifetime = leasePayments, // Total rent payments collected for this lease
                        Outstanding = outstanding, // Total outstanding for entire lease period
                        Status = historical ? (periodRemaining > 0 ? ERentStatus.UpcomingDue : ERentStatus.UpToDate) : RentCalculator.GetStatus(l, leasePaymentList, timezone, localToday),
                        PropertyImageUrl = l.PropertyImageUrl, // Already populated by AutoMapper
                        UpdatedAt = l.UpdatedAt,
                        PaymentIssueCount = historical ? 0 : paymentIssueCount,
                        ProcessingPaymentCount = historical ? 0 : processingPayments.Count,
                        OldestProcessingPaymentDate = oldestProcessingPaymentDate,
                        HasLongProcessingPayment = hasLongProcessingPayment,
                        PaymentIssueSummary = paymentIssueSummary
                    };
                }).ToList();

                // 🔹 Response DTO
                var response = new RentCollectionResponseDto
                {
                    Summary = new RentCollectionSummaryDto
                    {
                        PropertyId = propertyId,
                        Period = startOfMonth.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                        TotalMonthlyRent = totalMonthlyRent,
                        CurrentRentRoll = currentRentRoll,
                        CollectedThisMonth = collectedThisMonth,
                        CashReceivedThisMonth = cashReceivedThisMonth,
                        ScheduledRentBreakdown = scheduledRentBreakdown,
                        CashReceiptBreakdown = cashReceiptBreakdown,
                        ScheduledRentAllocations = scheduledRentAllocationBreakdown,
                        ExpectedThisMonth = expectedThisMonth,
                        RemainingThisMonth = historical ? Math.Max(0m, expectedThisMonth - collectedThisMonth) : remainingThisMonth,
                        Outstanding = outstanding,
                        Overdue = overdue,
                        CollectedLifetime = collectedLifetime,
                        SettlementProcessing = processingSettlements.Sum(p => p.AmountCents) / 100m,
                        SettlementProcessingCount = processingSettlements.Count,
                        SettlementHeld = heldSettlements.Sum(p => p.AmountCents) / 100m,
                        SettlementHeldCount = heldSettlements.Count,
                        SettlementAvailable = availableSettlements.Sum(p => p.AmountCents) / 100m,
                        SettlementAvailableCount = availableSettlements.Count,
                        SettlementTransferred = transferredSettlements.Sum(p => p.AmountCents) / 100m,
                        SettlementTransferredCount = transferredSettlements.Count,
                        SettlementBlocked = blockedSettlements.Sum(p => p.AmountCents) / 100m,
                        SettlementBlockedCount = blockedSettlements.Count,
                        SettlementReturned = returnedSettlements.Sum(p => Math.Min(p.AmountCents,
                            Math.Max(p.ReversedAmountCents,
                                Math.Max(p.ReversalTargetAmountCents,
                                    Math.Min(p.AmountCents, checked(p.RefundedAmountCents + p.DisputedAmountCents)))))) / 100m,
                        SettlementReturnedCount = returnedSettlements.Count,
                        SettlementReconciliationPending = reconciliationSettlements.Sum(p => p.AmountCents) / 100m,
                        SettlementReconciliationPendingCount = reconciliationSettlements.Count,
                        SettlementRecoveryFailed = recoveryFailedSettlements.Sum(p => p.AmountCents) / 100m,
                        SettlementRecoveryFailedCount = recoveryFailedSettlements.Count,
                        SettlementNeedsReview = reviewSettlements.Sum(p => p.AmountCents) / 100m,
                        SettlementNeedsReviewCount = reviewSettlements.Count,
                        LastUpdated = DateTime.UtcNow
                    },
                    RentRecords = rentRecords
                };

                return new ServiceResponse<RentCollectionResponseDto> { Data = response };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving rent collection");
                return ServiceResponse<RentCollectionResponseDto>.CreateError("Unable to retrieve rent collection right now.");
            }
        }


        public async Task<ServiceResponse<RentRecordDto>> AddPayment(AddPaymentDto newPayment)
        {
            try
            {
                // Validate lease exists - get organizationId from context
                var organizationId = GetOrganizationIdFromContext();
                if (!organizationId.HasValue)
                {
                    return ServiceResponse<RentRecordDto>.CreateError("Organization ID is required", "No organization context found");
                }

                var lease = await _leaseRepository.GetLeaseById(newPayment.LeaseId, organizationId.Value);
                if (lease == null || !lease.IsActive)
                {
                    return ServiceResponse<RentRecordDto>.CreateError("Lease not found or archived");
                }

                if (newPayment.TenantId.HasValue && !await _context.TenantLeases.AnyAsync(tl =>
                    tl.LeaseId == newPayment.LeaseId && tl.TenantId == newPayment.TenantId.Value))
                {
                    return ServiceResponse<RentRecordDto>.CreateError("Selected tenant does not belong to this lease");
                }

                var paymentServiceResponse = await _paymentService.AddManualPayment(newPayment, organizationId.Value);
                if (!paymentServiceResponse.Success)
                {
                    return ServiceResponse<RentRecordDto>.CreateError(paymentServiceResponse.Message ?? "Failed to add payment",
                        statusCode: paymentServiceResponse.StatusCode >= 400 ? paymentServiceResponse.StatusCode : 400);
                }

                // Get landlord ID from lease property and create notification
                try
                {
                    var leaseWithProperty = await _context.Leases
                        .Include(l => l.Unit)
                            .ThenInclude(u => u.Property)
                        .FirstOrDefaultAsync(l => l.Id == newPayment.LeaseId);

                    if (leaseWithProperty != null)
                    {
                        var landlordId = leaseWithProperty.Unit.Property.LandlordId;

                        // Determine performer name
                        string? performedByName = null;
                        if (newPayment.CreatedByUserId.HasValue)
                        {
                            var user = await _userRepository.GetUser(newPayment.CreatedByUserId.Value);
                            performedByName = user != null ? $"{user.FirstName} {user.LastName}".Trim() : null;
                        }
                        else if (!string.IsNullOrEmpty(newPayment.Method) &&
                            (newPayment.Method.Contains("Online", StringComparison.OrdinalIgnoreCase) ||
                             newPayment.Method.Contains("Stripe", StringComparison.OrdinalIgnoreCase)))
                        {
                            performedByName = "Tenant Payment";
                        }
                        else
                        {
                            performedByName = "System";
                        }

                        // Create notification for payment confirmation
                        var notificationDto = new CreateNotificationDto
                        {
                            UserId = landlordId,
                            Type = ENotificationType.Payment,
                            Title = "Payment Received",
                            Message = $"Payment of ${newPayment.Amount:F2} was received for {lease.PropertyName} on {newPayment.PaymentDate:MM/dd/yyyy}",
                            RelatedId = newPayment.LeaseId,
                            SendEmail = true,
                            SendSMS = true,
                            PerformedByUserId = newPayment.CreatedByUserId,
                            PerformedByName = performedByName ?? "System"
                        };

                        await _notificationService.CreateNotification(notificationDto);
                    }
                }
                catch (Exception ex)
                {
                    // Log but don't fail payment processing if notification fails
                    _logger.LogWarning(ex, "Failed to create notification for payment {LeaseId}", newPayment.LeaseId);
                }

                // Return updated rent record (rent-only payments for balance/overdue)
                var payments = await _paymentRepository.GetRentPaymentsByLeaseId(newPayment.LeaseId);
                var feePayments = await _context.Payments
                    .AsNoTracking()
                    .Where(p => p.LeaseId == newPayment.LeaseId && p.FeeId.HasValue)
                    .Select(p => new LoadPaymentDto
                    {
                        Id = p.Id,
                        LeaseId = p.LeaseId,
                        Amount = p.Amount,
                        PaymentDate = p.PaymentDate,
                        Status = p.Status,
                        FeeId = p.FeeId
                    })
                    .ToListAsync();
                var rentPayments = payments
                    .Where(p => BalanceCreditingStatuses.Contains(p.Status ?? string.Empty))
                    .Sum(p => p.Amount);
                var timezone = await GetCurrentUserTimezone();
                var localToday = string.IsNullOrWhiteSpace(timezone)
                    ? DateTime.Today
                    : TimezoneHelper.GetLocalToday(timezone);
                var rentBalance = RentCalculator.GetRentBalance(lease, payments, timezone, localToday);

                var rentRecord = new RentRecordDto
                {
                    Id = lease.Id,
                    Tenants = lease.Tenants.ToList(),
                    PropertyName = lease.PropertyName,
                    PropertyType = Enum.Parse<Enums.EPropertyType>(lease.PropertyType),
                    UnitName = lease.UnitName,
                    RentAmount = lease.RentAmount ?? 0m,
                    DueDate = lease.NextDueDate ?? DateTime.UtcNow,
                    OverdueAmount = rentBalance.OverdueAmount,
                    RentDue = rentBalance.RentDue,
                    RentDueIsOverdue = rentBalance.IsOverdue,
                    NextMonthRent = RentCalculator.GetNextMonthRent(lease, payments, localToday),
                    OldestOverdueRentDueDate = rentBalance.OldestOverdueRentDueDate,
                    CurrentMonthRentDue = rentBalance.CurrentMonthRentDue,
                    CurrentMonthRentDueDate = rentBalance.CurrentMonthRentDueDate,
                    CurrentMonthRentIsOverdue = rentBalance.OverdueAmount > rentBalance.PriorPeriodOverdueRent,
                    PriorPeriodOverdueRent = rentBalance.PriorPeriodOverdueRent,
                    UnpaidFees = RentCalculator.GetUnpaidFeeBalances(lease, feePayments),
                    AmountDueNow = rentBalance.RentDue,
                    CollectedLifetime = rentPayments,
                    Outstanding = RentCalculator.OutstandingForLease(lease, payments),
                    LeaseId = lease.Id,
                    Status = RentCalculator.GetStatus(lease, payments, timezone, localToday)
                };

                return new ServiceResponse<RentRecordDto> { Data = rentRecord };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing payment");
                return ServiceResponse<RentRecordDto>.CreateError("Error processing payment", ex.Message);
            }
        }

        public async Task<ServiceResponse<bool>> SendRentReminder(long leaseId)
        {
            try
            {
                // Get lease with tenants - filter by organizationId from context
                var organizationId = GetOrganizationIdFromContext();
                if (!organizationId.HasValue)
                {
                    return ServiceResponse<bool>.CreateError("Organization ID is required", "No organization context found");
                }

                var lease = await _leaseRepository.GetLeaseById(leaseId, organizationId.Value);
                if (lease == null || !lease.IsActive)
                {
                    return ServiceResponse<bool>.CreateError("Lease not found or archived");
                }

                // Get rent-only payments to determine if overdue
                var payments = await _paymentRepository.GetRentPaymentsByLeaseId(leaseId);
                var timezone = await GetCurrentUserTimezone();
                var today = string.IsNullOrWhiteSpace(timezone)
                    ? DateTime.Today
                    : TimezoneHelper.GetLocalToday(timezone);
                var balance = RentCalculator.GetRentBalance(lease, payments, timezone, today);
                var status = RentCalculator.GetStatus(lease, payments, timezone, today);
                if (!lease.StartDate.HasValue || !lease.EndDate.HasValue || !lease.RentDueDay.HasValue)
                    return ServiceResponse<bool>.CreateError("Lease is missing required date information");

                var nextDueDate = balance.CurrentMonthRentDueDate
                    ?? RentCalculator.CalculateNextDueDate(lease.StartDate.Value, lease.EndDate.Value, lease.RentDueDay.Value, timezone);
                var daysUntilDue = (nextDueDate - today).Days;

                // Determine message based on status
                string title;
                string message;
                if (status == Enums.ERentStatus.Overdue)
                {
                    title = "Rent Overdue Reminder";
                    message = $"Reminder: Your rent of ${lease.RentAmount:F2} for {lease.PropertyName} is overdue. Total overdue amount: ${balance.OverdueAmount:F2}. Please make a payment as soon as possible.";
                }
                else if (daysUntilDue == 0)
                {
                    title = "Rent Due Today";
                    message = $"Reminder: Your rent of ${lease.RentAmount:F2} for {lease.PropertyName} is due today ({nextDueDate:MM/dd/yyyy}).";
                }
                else if (daysUntilDue < 0)
                {
                    title = "Rent Due Reminder";
                    message = $"Reminder: Your rent of ${balance.RentDue:F2} for {lease.PropertyName} was due on {nextDueDate:MM/dd/yyyy} and is currently within the lease grace period.";
                }
                else
                {
                    title = "Rent Due Reminder";
                    message = $"Reminder: Your rent of ${lease.RentAmount:F2} for {lease.PropertyName} is due in {daysUntilDue} day{(daysUntilDue == 1 ? "" : "s")} on {nextDueDate:MM/dd/yyyy}.";
                }

                // Send notifications to all tenants on the lease
                int notificationsSent = 0;
                foreach (var tenant in lease.Tenants)
                {
                    if (tenant.UserId.HasValue)
                    {
                        try
                        {
                            var tenantNotificationDto = new CreateNotificationDto
                            {
                                UserId = tenant.UserId.Value,
                                Type = ENotificationType.Rent,
                                Title = title,
                                Message = message,
                                RelatedId = leaseId,
                                SendEmail = true, // Always attempt to send, tenant settings will control actual delivery
                                SendSMS = true
                            };

                            await _notificationService.CreateNotification(tenantNotificationDto);
                            notificationsSent++;
                            _logger.LogInformation("Rent reminder sent to tenant UserId {UserId} for lease {LeaseId}", tenant.UserId.Value, leaseId);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Failed to send rent reminder to tenant UserId {UserId} for lease {LeaseId}", tenant.UserId.Value, leaseId);
                        }
                    }
                }

                if (notificationsSent == 0)
                {
                    return ServiceResponse<bool>.CreateError("No tenants with user accounts found on this lease");
                }

                _logger.LogInformation("Rent reminder sent to {Count} tenant(s) for lease {LeaseId}", notificationsSent, leaseId);
                return new ServiceResponse<bool> { Data = true, Message = $"Reminder sent to {notificationsSent} tenant(s)" };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending rent reminder for lease {LeaseId}", leaseId);
                return ServiceResponse<bool>.CreateError("Error sending rent reminder", ex.Message);
            }
        }
    }
}
