using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.Leases;
using brownstone_hub_api.Repositories.MaintenanceRequests;
using brownstone_hub_api.Repositories.Payments;
using brownstone_hub_api.Repositories.Properties;
using brownstone_hub_api.Repositories.Users;
using brownstone_hub_api.Services.NotificationService;
using brownstone_hub_api.Services.PaymentService;
using brownstone_hub_api.Services.RentCollectionService;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.RentCollection;

public sealed class RentCollectionSettlementSummaryTests : IDisposable
{
    private const long OrganizationId = 41;
    private readonly DataContext _context;
    private readonly Mock<ILeaseRepository> _leases = new();
    private readonly Mock<IPaymentRepository> _payments = new();
    private readonly Mock<IPaymentService> _paymentService = new();
    private readonly RentCollectionService _sut;

    public RentCollectionSettlementSummaryTests()
    {
        _context = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase($"rent-settlement-summary-{Guid.NewGuid()}").Options);

        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, true))
            .ReturnsAsync([ActiveLease(101), ActiveLease(102)]);
        _payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId))
            .ReturnsAsync([]);

        var httpContext = new DefaultHttpContext();
        httpContext.Items["OrganizationId"] = OrganizationId;
        _sut = new RentCollectionService(
            Mock.Of<IPropertyRepository>(),
            _leases.Object,
            _payments.Object,
            _paymentService.Object,
            Mock.Of<IMaintenanceRequestRepository>(),
            Mock.Of<INotificationService>(),
            _context,
            new HttpContextAccessor { HttpContext = httpContext },
            Mock.Of<IUserRepository>(),
            Mock.Of<ILogger<RentCollectionService>>());
    }

    [Fact]
    public async Task GetRentCollection_GroupsExactSettlementAmountsAndCounts_WithinOrganizationAndActiveLeaseScope()
    {
        AddSettlement(1, 101, OrganizationId, StripeRentPaymentStatus.Created, 101);
        AddSettlement(2, 102, OrganizationId, StripeRentPaymentStatus.Processing, 202);
        AddSettlement(3, 101, OrganizationId, StripeRentPaymentStatus.Held, 303, DateTimeOffset.UtcNow.AddDays(2));
        AddSettlement(4, 101, OrganizationId, StripeRentPaymentStatus.Held, 404, DateTimeOffset.UtcNow.AddMinutes(-1));
        AddSettlement(5, 102, OrganizationId, StripeRentPaymentStatus.TransferPending, 505);
        AddSettlement(6, 101, OrganizationId, StripeRentPaymentStatus.Transferred, 606);
        AddSettlement(7, 101, OrganizationId, StripeRentPaymentStatus.Blocked, 707);
        AddSettlement(8, 101, OrganizationId, StripeRentPaymentStatus.TransferReconciliationPending, 808);
        AddSettlement(9, 102, OrganizationId, StripeRentPaymentStatus.ReversalPending, 909);
        AddSettlement(10, 102, OrganizationId, StripeRentPaymentStatus.Reversed, 1_010);
        _context.StripeRentPayments.Local.Single(payment => payment.Id == 9).RefundedAmountCents = 109;
        _context.StripeRentPayments.Local.Single(payment => payment.Id == 9).ReversalTargetAmountCents = 109;
        _context.StripeRentPayments.Local.Single(payment => payment.Id == 10).DisputedAmountCents = 210;
        _context.StripeRentPayments.Local.Single(payment => payment.Id == 10).ReversedAmountCents = 210;
        AddSettlement(11, 102, OrganizationId, StripeRentPaymentStatus.RecoveryFailed, 1_111);

        // Both records are outside the caller's settlement scope and must not affect any bucket.
        AddSettlement(12, 101, 99, StripeRentPaymentStatus.Transferred, 90_000);
        AddSettlement(13, 999, OrganizationId, StripeRentPaymentStatus.Held, 80_000);
        await _context.SaveChangesAsync();

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeTrue();
        result.Data!.Summary.SettlementProcessing.Should().Be(3.03m);
        result.Data.Summary.SettlementProcessingCount.Should().Be(2);
        result.Data.Summary.SettlementHeld.Should().Be(3.03m);
        result.Data.Summary.SettlementHeldCount.Should().Be(1);
        result.Data.Summary.SettlementAvailable.Should().Be(9.09m);
        result.Data.Summary.SettlementAvailableCount.Should().Be(2);
        result.Data.Summary.SettlementTransferred.Should().Be(6.06m);
        result.Data.Summary.SettlementTransferredCount.Should().Be(1);
        result.Data.Summary.SettlementBlocked.Should().Be(7.07m);
        result.Data.Summary.SettlementBlockedCount.Should().Be(1);
        result.Data.Summary.SettlementReturned.Should().Be(3.19m);
        result.Data.Summary.SettlementReturnedCount.Should().Be(2);
        result.Data.Summary.SettlementReconciliationPending.Should().Be(8.08m);
        result.Data.Summary.SettlementReconciliationPendingCount.Should().Be(1);
        result.Data.Summary.SettlementRecoveryFailed.Should().Be(11.11m);
        result.Data.Summary.SettlementRecoveryFailedCount.Should().Be(1);
    }

    [Fact]
    public async Task AddPayment_CollectedLifetime_OnlySumsFinalizedStatuses()
    {
        var lease = ActiveLease(101);
        lease.StartDate = DateTime.Today.AddMonths(-1);
        lease.EndDate = DateTime.Today.AddMonths(1);
        _leases.Setup(repository => repository.GetLeaseById(101, OrganizationId)).ReturnsAsync(lease);
        _paymentService.Setup(service => service.AddManualPayment(It.IsAny<AddPaymentDto>(), OrganizationId))
            .ReturnsAsync(new ServiceResponse<List<LoadPaymentDto>>
            {
                Data = [new LoadPaymentDto { Id = 9, LeaseId = 101, Amount = 200m, Status = "Processing", PaymentDate = DateTime.UtcNow }]
            });
        _payments.Setup(repository => repository.GetRentPaymentsByLeaseId(101)).ReturnsAsync([
            new LoadPaymentDto { Id = 1, LeaseId = 101, Amount = 100m, Status = "Completed", PaymentDate = DateTime.UtcNow },
            new LoadPaymentDto { Id = 2, LeaseId = 101, Amount = 200m, Status = "Processing", PaymentDate = DateTime.UtcNow },
            new LoadPaymentDto { Id = 3, LeaseId = 101, Amount = 300m, Status = "Failed", PaymentDate = DateTime.UtcNow }
        ]);

        var result = await _sut.AddPayment(new AddPaymentDto
        {
            LeaseId = 101,
            Amount = 200m,
            Status = "Processing",
            PaymentDate = DateTime.UtcNow
        });

        result.Success.Should().BeTrue();
        result.Data!.CollectedLifetime.Should().Be(100m);
    }

    [Fact]
    public async Task GetRentCollection_ProjectsCanonicalRentBalanceIntoRecordAndPortfolioSummary()
    {
        var lease = ActiveLease(101);
        lease.RentAmount = 1_000m;
        lease.RentDueDay = 1;
        var previousMonth = DateTime.Today.AddMonths(-1);
        lease.StartDate = new DateTime(previousMonth.Year, previousMonth.Month, 1);
        lease.EndDate = DateTime.Today.AddYears(1);
        lease.Fees =
        [
            new LeaseFeeDto { Id = 10, LeaseId = lease.Id, IsLateFee = true, AppliedAfterDays = 40 }
        ];
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, true))
            .ReturnsAsync([lease]);
        _payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId))
            .ReturnsAsync([
                new LoadPaymentDto { LeaseId = lease.Id, Amount = 1_000m, Status = "Completed", PaymentDate = lease.StartDate.Value }
            ]);

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeTrue();
        result.Data!.Summary.RemainingThisMonth.Should().Be(1_000m);
        result.Data.Summary.Overdue.Should().Be(0m);
        result.Data.RentRecords.Should().ContainSingle();
        var record = result.Data.RentRecords.Single();
        record.RentDue.Should().Be(1_000m);
        record.RentDueIsOverdue.Should().BeFalse();
        record.CurrentMonthRentDue.Should().Be(1_000m);
        record.OverdueAmount.Should().Be(0m);
        result.Data.Summary.Period.Should().Be(DateTime.Today.ToString("yyyy-MM"));
        record.OldestOverdueRentDueDate.Should().BeNull();
    }

    [Fact]
    public async Task GetRentCollection_ProjectsOldestOverdueRentDueDate()
    {
        var lease = ActiveLease(101);
        lease.RentAmount = 1_000m;
        lease.RentDueDay = 1;
        lease.StartDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-2);
        lease.EndDate = DateTime.Today.AddYears(1);
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, true)).ReturnsAsync([lease]);

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeTrue();
        result.Data!.Summary.Overdue.Should().BeGreaterThan(0m);
        result.Data.RentRecords.Single().OldestOverdueRentDueDate.Should().Be(lease.StartDate.Value);
    }

    [Fact]
    public async Task GetRentCollection_DoesNotCountAnOverduePaymentAsCurrentMonthCollection()
    {
        var lease = ActiveLease(101);
        lease.RentAmount = 1_000m;
        lease.RentDueDay = 1;
        var previousMonth = DateTime.Today.AddMonths(-1);
        lease.StartDate = new DateTime(previousMonth.Year, previousMonth.Month, 1);
        lease.EndDate = DateTime.Today.AddYears(1);
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, true))
            .ReturnsAsync([lease]);
        _payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId))
            .ReturnsAsync([
                new LoadPaymentDto
                {
                    LeaseId = lease.Id,
                    Amount = 1_000m,
                    Status = "Completed",
                    PaymentDate = DateTime.Today
                }
            ]);

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeTrue();
        result.Data!.Summary.ExpectedThisMonth.Should().Be(1_000m);
        result.Data.Summary.CollectedThisMonth.Should().Be(0m,
            "the current-month payment is allocated to the oldest unpaid month first");
    }

    [Fact]
    public async Task GetRentCollection_SeparatesCurrentRentCreditFromCashReceivedDuringTheMonth()
    {
        var lease = ActiveLease(101);
        lease.RentAmount = 1_000m;
        lease.RentDueDay = 1;
        lease.StartDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        lease.EndDate = DateTime.Today.AddYears(1);
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, true)).ReturnsAsync([lease]);
        _payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId)).ReturnsAsync([
            new LoadPaymentDto { Id = 1, LeaseId = lease.Id, Amount = 1_000m, Status = "Completed", PaymentDate = DateTime.Today },
            new LoadPaymentDto { Id = 2, LeaseId = lease.Id, Amount = 1_056m, Status = "Paid", PaymentDate = DateTime.Today }
        ]);

        var receiptDate = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Utc);
        var lastMonth = receiptDate.AddMonths(-1);
        var property = new Property { Id = 1_001, OrganizationId = OrganizationId, Name = "Oak" };
        var unit = new Unit { Id = 1_002, Property = property, PropertyId = property.Id, OrganizationId = OrganizationId, Name = "1A" };
        var persistedLease = new Lease { Id = lease.Id, Unit = unit, UnitId = unit.Id, OrganizationId = null };
        var deletedLease = new Lease { Id = 1_003, Unit = unit, UnitId = unit.Id, OrganizationId = OrganizationId, IsDeleted = true };
        _context.AddRange(property, unit, persistedLease, deletedLease,
            new Payment { Id = 1, Lease = persistedLease, LeaseId = lease.Id, PropertyId = property.Id, OrganizationId = OrganizationId,
                Amount = 1_000m, Status = "Completed", PaymentDate = receiptDate },
            new Payment { Id = 2, Lease = persistedLease, LeaseId = lease.Id, PropertyId = property.Id, OrganizationId = OrganizationId,
                Amount = 1_056m, Status = "Paid", PaymentDate = receiptDate },
            new Payment { Id = 3, Lease = persistedLease, LeaseId = lease.Id, PropertyId = property.Id, OrganizationId = OrganizationId,
                Amount = 110m, Status = "Succeeded", PaymentDate = receiptDate, DepositId = 301 },
            new Payment { Id = 4, Lease = persistedLease, LeaseId = lease.Id, PropertyId = property.Id, OrganizationId = OrganizationId,
                Amount = 800m, Status = "Refunded", PaymentDate = receiptDate },
            new Payment { Id = 5, Lease = persistedLease, LeaseId = lease.Id, PropertyId = property.Id, OrganizationId = OrganizationId,
                Amount = 700m, Status = "Failed", PaymentDate = receiptDate },
            new Payment { Id = 6, Lease = persistedLease, LeaseId = lease.Id, PropertyId = property.Id, OrganizationId = OrganizationId,
                Amount = 600m, Status = "Completed", PaymentDate = lastMonth },
            new Payment { Id = 7, Lease = deletedLease, LeaseId = deletedLease.Id, PropertyId = property.Id, OrganizationId = OrganizationId,
                Amount = 500m, Status = "Completed", PaymentDate = receiptDate },
            new Payment { Id = 8, Lease = persistedLease, LeaseId = lease.Id, PropertyId = property.Id, OrganizationId = 99,
                Amount = 400m, Status = "Completed", PaymentDate = receiptDate });
        await _context.SaveChangesAsync();

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeTrue();
        result.Data!.Summary.CollectedThisMonth.Should().Be(1_000m,
            "current-period collection remains an oldest-unpaid credit allocation");
        result.Data.Summary.CashReceivedThisMonth.Should().Be(2_166m,
            "cash received uses Finances' raw posted payment-date basis, excluding refunded, dated-out, and deleted-lease rows");
        result.Data.Summary.CashReceiptBreakdown.Should().BeEquivalentTo([
            new { PaymentId = 1L, Amount = 1_000m, Type = "Rent", AppliedToScheduledRent = 0m },
            new { PaymentId = 2L, Amount = 1_056m, Type = "Rent", AppliedToScheduledRent = 1_000m },
            new { PaymentId = 3L, Amount = 110m, Type = "Deposit", AppliedToScheduledRent = 0m }
        ], options => options.ExcludingMissingMembers());
        result.Data.Summary.CashReceiptBreakdown.Sum(receipt => receipt.Amount).Should().Be(result.Data.Summary.CashReceivedThisMonth);
        result.Data.Summary.ScheduledRentAllocations.Should().ContainSingle().Which.Amount.Should().Be(1_000m);
        result.Data.Summary.CashReceiptBreakdown.Sum(receipt => receipt.Amount - receipt.AppliedToScheduledRent).Should().Be(1_166m);
    }

    [Fact]
    public async Task GetRentCollection_HistoricalMonth_IncludesEndedLeaseAndAllocatesFinalizedCredits()
    {
        var period = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-2);
        var endedLease = ActiveLease(101);
        endedLease.IsActive = false;
        endedLease.RentAmount = 1_000m;
        endedLease.StartDate = period;
        endedLease.EndDate = period.AddMonths(1).AddDays(-1);
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, false))
            .ReturnsAsync([endedLease]);
        _payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId))
            .ReturnsAsync([
                new LoadPaymentDto { LeaseId = 101, Amount = 400m, Status = "Completed", PaymentDate = DateTime.Today },
                new LoadPaymentDto { LeaseId = 101, Amount = 600m, Status = "Processing", PaymentDate = DateTime.Today }
            ]);

        var result = await _sut.GetRentCollection(OrganizationId, month: period);

        result.Success.Should().BeTrue();
        result.Data!.Summary.Period.Should().Be(period.ToString("yyyy-MM"));
        result.Data!.Summary.ExpectedThisMonth.Should().Be(1_000m);
        result.Data.Summary.CollectedThisMonth.Should().Be(400m);
        result.Data.RentRecords.Should().ContainSingle();
        result.Data.RentRecords.Single().CurrentMonthRentDue.Should().Be(600m);
        _leases.Verify(repository => repository.GetLeasesByOrganizationId(OrganizationId, false), Times.Once);
    }

    [Fact]
    public async Task HistoricalMonth_ExcludesLeasesOutsidePeriodAndRecalculatesSummary()
    {
        var period = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-2);
        var overlapping = ActiveLease(101);
        overlapping.StartDate = period;
        overlapping.EndDate = period.AddMonths(1).AddDays(-1);
        overlapping.RentAmount = 1200m;
        var later = ActiveLease(102);
        later.StartDate = period.AddMonths(1);
        later.EndDate = period.AddMonths(3).AddDays(-1);
        later.RentAmount = 1500m;
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, false))
            .ReturnsAsync([overlapping, later]);
        _payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId))
            .ReturnsAsync([new LoadPaymentDto { LeaseId = 101, Amount = 1200m, Status = "Completed", PaymentDate = period.AddDays(2) }]);

        var result = await _sut.GetRentCollection(OrganizationId, month: period);

        result.Success.Should().BeTrue();
        result.Data!.RentRecords.Select(record => record.LeaseId).Should().Equal(101);
        result.Data.Summary.ExpectedThisMonth.Should().Be(1200m);
        result.Data.Summary.CollectedThisMonth.Should().Be(1200m);
    }

    [Theory]
    [InlineData(10, 0, true)]
    [InlineData(4, 5, false)]
    public async Task HistoricalMonth_ReportsPaidLateOnlyAfterGrace(int paymentDayOffset, int graceDays, bool paidLate)
    {
        var period = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-2);
        var lease = ActiveLease(101);
        lease.StartDate = period;
        lease.EndDate = period.AddMonths(1).AddDays(-1);
        lease.RentAmount = 1000m;
        lease.RentDueDay = 1;
        lease.Fees = [new LeaseFeeDto { IsLateFee = true, AppliedAfterDays = graceDays }];
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, false)).ReturnsAsync([lease]);
        _payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId))
            .ReturnsAsync([new LoadPaymentDto { LeaseId = 101, Amount = 1000m, Status = "Completed", PaymentDate = period.AddDays(paymentDayOffset) }]);

        var result = await _sut.GetRentCollection(OrganizationId, month: period);

        result.Success.Should().BeTrue();
        result.Data!.RentRecords.Single().PaidLateForMonth.Should().Be(paidLate);
        result.Data.RentRecords.Single().CurrentMonthRentDue.Should().Be(0m);
        result.Data.Summary.CollectedThisMonth.Should().Be(1000m);
    }

    [Fact]
    public async Task CurrentMonth_ExcludesFutureActiveLeaseFromRowsAndExpected()
    {
        var future = ActiveLease(101);
        future.StartDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(1);
        future.EndDate = future.StartDate.Value.AddMonths(12).AddDays(-1);
        future.RentAmount = 1000m;
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, true)).ReturnsAsync([future]);

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeTrue();
        result.Data!.RentRecords.Should().BeEmpty();
        result.Data.Summary.ExpectedThisMonth.Should().Be(0m);
        result.Data.Summary.CollectedThisMonth.Should().Be(0m);
        result.Data.Summary.CurrentRentRoll.Should().Be(0m);
    }

    [Fact]
    public async Task GetRentCollection_SeparatesCurrentRentRollFromLaterStartingLease()
    {
        var currentOne = ActiveLease(101);
        currentOne.RentAmount = 2_100m;
        currentOne.StartDate = DateTime.Today.AddMonths(-2);
        currentOne.EndDate = DateTime.Today.AddYears(1);
        var currentTwo = ActiveLease(102);
        currentTwo.RentAmount = 2_100m;
        currentTwo.StartDate = DateTime.Today.AddMonths(-1);
        currentTwo.EndDate = DateTime.Today.AddYears(1);
        var laterStart = ActiveLease(103);
        laterStart.RentAmount = 1_000m;
        laterStart.StartDate = DateTime.Today.AddDays(1);
        laterStart.EndDate = laterStart.StartDate.Value.AddYears(1);
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, true))
            .ReturnsAsync([currentOne, currentTwo, laterStart]);
        AddLiveRentRollLease(currentOne.Id, 301, 2_100m, "Monthly", DateTime.Today.AddMonths(-2));
        AddLiveRentRollLease(currentTwo.Id, 302, 2_100m, "Monthly", DateTime.Today.AddMonths(-1));
        AddLiveRentRollLease(laterStart.Id, 303, 1_000m, "Monthly", DateTime.Today.AddDays(1));

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeTrue();
        result.Data!.Summary.CurrentRentRoll.Should().Be(4_200m);
        var rows = result.Data.Summary.ScheduledRentBreakdown;
        rows.Sum(row => row.CurrentRentRoll).Should().Be(4_200m);
        rows.Sum(row => row.ScheduledRent).Should().Be(result.Data.Summary.ExpectedThisMonth);
        if (DateTime.Today.AddDays(1).Month == DateTime.Today.Month)
            rows.Should().ContainSingle(row => row.LeaseId == laterStart.Id).Which.CurrentRentRoll.Should().Be(0m);
    }

    [Fact]
    public async Task GetRentCollection_CurrentRentRollUsesMonthlyEquivalentsAndOneLiveLongTermLeasePerUnit()
    {
        AddLiveRentRollLease(211, 311, 100m, "Weekly", DateTime.Today.AddMonths(-2));
        AddLiveRentRollLease(212, 312, 700m, "Monthly", DateTime.Today.AddMonths(-2));
        AddLiveRentRollLease(213, 312, 900m, "Monthly", DateTime.Today.AddDays(-1));
        AddLiveRentRollLease(214, 313, 500m, "Monthly", DateTime.Today.AddMonths(-2), ERentalMode.ShortTerm);

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeTrue();
        result.Data!.Summary.CurrentRentRoll.Should().Be(100m * 52m / 12m + 900m);
    }

    [Fact]
    public async Task GetRentCollection_DoesNotExposeInternalErrors()
    {
        _leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, true))
            .ThrowsAsync(new InvalidOperationException("database-host=secret.internal; password=hunter2"));

        var result = await _sut.GetRentCollection(OrganizationId);

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Unable to retrieve rent collection right now.");
        result.Message.Should().NotContain("secret.internal").And.NotContain("hunter2");
        result.Errors.Details.Should().NotContain("secret.internal").And.NotContain("hunter2");
        result.Errors.InnerException.Should().NotContain("secret.internal").And.NotContain("hunter2");
    }

    private static LoadLeaseDto ActiveLease(long id) => new()
    {
        Id = id,
        OrganizationId = OrganizationId,
        IsActive = true,
        PropertyId = id,
        PropertyName = $"Property {id}",
        PropertyType = "SingleFamily",
        UnitName = "Main",
        RentAmount = 0m,
        RentFrequency = "Monthly",
        RentDueDay = 1,
        StartDate = DateTime.Today,
        EndDate = DateTime.Today.AddYears(1)
    };

    private void AddLiveRentRollLease(long leaseId, long unitId, decimal rent, string frequency, DateTime start,
        ERentalMode rentalMode = ERentalMode.LongTerm)
    {
        var property = _context.Properties.Local.SingleOrDefault(existing => existing.Id == unitId + 1_000)
            ?? new Property { Id = unitId + 1_000, OrganizationId = OrganizationId };
        var unit = _context.Units.Local.SingleOrDefault(existing => existing.Id == unitId)
            ?? new Unit { Id = unitId, PropertyId = property.Id, Property = property, RentalMode = rentalMode };
        var lease = new Lease
        {
            Id = leaseId, UnitId = unit.Id, Unit = unit, OrganizationId = OrganizationId, IsActive = true,
            StartDate = start, EndDate = DateTime.Today.AddYears(1), RentAmount = rent, RentFrequency = frequency
        };
        _context.Add(lease);
        _context.SaveChanges();
    }

    private void AddSettlement(long id, long leaseId, long organizationId, StripeRentPaymentStatus status, long cents,
        DateTimeOffset? transferEligibleAt = null)
    {
        _context.StripeRentPayments.Add(new StripeRentPayment
        {
            Id = id,
            OperationId = $"op_{id}",
            PaymentIntentId = $"pi_{id}",
            LeaseId = leaseId,
            OrganizationId = organizationId,
            TenantUserId = 501,
            AmountCents = cents,
            DestinationStripeAccountId = "acct_test",
            Status = status,
            TransferEligibleAt = transferEligibleAt,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
    }

    public void Dispose() => _context.Dispose();
}
