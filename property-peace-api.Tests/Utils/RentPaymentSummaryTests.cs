using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Utils;
using FluentAssertions;
using Xunit;

namespace brownstone_hub_api.Tests.Services.RentCollection;

public sealed class RentPaymentSummaryTests
{
    [Fact]
    public void PeriodAllocations_ReverseTheAppliedCreditWhenAPaymentIsAdjusted()
    {
        var period = new DateTime(2026, 12, 1);
        var lease = ActiveMonthlyLease(period.AddMonths(-1), period.AddMonths(2), 1_000m);
        var payments = new List<LoadPaymentDto>
        {
            new() { Id = 1, LeaseId = lease.Id, Amount = 2_050m, Status = "Completed", PaymentDate = period.AddDays(-1) },
            new() { Id = 2, LeaseId = lease.Id, Amount = -200m, Status = "Completed", PaymentDate = period.AddDays(2) }
        };

        var allocations = RentCalculator.AllocatedPaymentsForPeriod(lease, payments, period, period.AddMonths(1));

        allocations[1].Should().Be(1_000m);
        allocations[2].Should().Be(-150m);
        allocations.Values.Sum().Should().Be(RentCalculator.CollectedForPeriod(lease, payments, period, period.AddMonths(1)));
        allocations.Values.Sum().Should().Be(850m);
    }

    [Fact]
    public void NextMonthRent_UsesTheLeaseDueDayAndCountsOnlyFinalizedRentCredits()
    {
        var today = new DateTime(2027, 1, 15);
        var lease = ActiveMonthlyLease(new DateTime(2026, 12, 1), new DateTime(2027, 2, 28), 1_000m);
        lease.RentDueDay = 31;
        var payments = new List<LoadPaymentDto>
        {
            new() { LeaseId = lease.Id, Amount = 1_500m, Status = "Completed", PaymentDate = today },
            new() { LeaseId = lease.Id, Amount = 500m, Status = "Processing" },
            new() { LeaseId = lease.Id, Amount = 500m, Status = "Completed", FeeId = 4 },
            new() { LeaseId = lease.Id, Amount = 500m, Status = "Completed", DepositId = 5 }
        };
        var nextMonth = RentCalculator.GetNextMonthRent(lease, payments, today)!;
        nextMonth.DueDate.Should().Be(new DateOnly(2027, 2, 28));
        nextMonth.EarlierRentDue.Should().Be(500m);
        nextMonth.Amount.Should().Be(1_000m);

        payments.Add(new() { LeaseId = lease.Id, Amount = 900m, Status = "Completed", PaymentDate = today });
        nextMonth = RentCalculator.GetNextMonthRent(lease, payments, today)!;
        nextMonth.EarlierRentDue.Should().Be(0m);
        nextMonth.Amount.Should().Be(600m);

        payments.Add(new() { LeaseId = lease.Id, Amount = 600m, Status = "Completed", PaymentDate = today });
        RentCalculator.GetNextMonthRent(lease, payments, today).Should().BeNull();
        RentCalculator.GetRentBalance(lease, payments, today: new DateTime(2027, 2, 28)).RentDue.Should().Be(0m);
    }

    [Fact]
    public void NextMonthRent_DoesNotOfferAnInstallmentAfterTheLeaseEnds()
    {
        var lease = ActiveMonthlyLease(new DateTime(2026, 12, 1), new DateTime(2027, 1, 31), 1_000m);
        RentCalculator.GetNextMonthRent(lease, [], new DateTime(2027, 1, 15)).Should().BeNull();
    }

    [Fact]
    public void CurrentBillingPeriodRent_MonthlySkipsPaidDueDatesAndClampsShortMonths()
    {
        var start = new DateTime(2027, 1, 1);
        var lease = ActiveMonthlyLease(start, new DateTime(2027, 3, 31), 1_200m);
        lease.RentDueDay = 31;
        var payments = new List<LoadPaymentDto>
        {
            new() { LeaseId = lease.Id, Amount = 1_200m, Status = "Completed" },
            new() { LeaseId = lease.Id, Amount = 1_200m, Status = "Processing" }
        };
        var dueToday = new DateTime(2027, 1, 31);

        RentCalculator.GetCurrentBillingPeriodRent(lease, payments, dueToday)!.NextUnpaidDueDate.Should().Be(new DateOnly(2027, 2, 28));
        payments[0].Amount = 2_399m;
        RentCalculator.GetCurrentBillingPeriodRent(lease, payments, dueToday)!.NextUnpaidDueDate.Should().Be(new DateOnly(2027, 2, 28));
        payments[0].Amount = 2_400m;
        RentCalculator.GetCurrentBillingPeriodRent(lease, payments, dueToday)!.NextUnpaidDueDate.Should().Be(new DateOnly(2027, 3, 31));
        payments[0].Amount = 3_600m;
        var prepaid = RentCalculator.GetCurrentBillingPeriodRent(lease, payments, dueToday)!;
        prepaid.NextUnpaidDueDate.Should().BeNull();
        prepaid.PaidInFull.Should().BeTrue();

        lease.RentDueDay = 1;
        payments[0].Amount = 3_599m;
        var noneUpcoming = RentCalculator.GetCurrentBillingPeriodRent(lease, payments, new DateTime(2027, 3, 2))!;
        noneUpcoming.NextUnpaidDueDate.Should().BeNull();
        noneUpcoming.PaidInFull.Should().BeFalse();
    }

    [Theory]
    [InlineData("Weekly", 300, 7)]
    [InlineData("Yearly", 12000, 365)]
    public void CurrentBillingPeriodRent_UsesOnlyPeriodsThroughToday(string frequency, int rent, int cycleDays)
    {
        var start = new DateTime(2026, 11, 1);
        var lease = ActiveMonthlyLease(start, start.AddYears(2).AddDays(-1), rent);
        lease.RentFrequency = frequency;
        var payments = new List<LoadPaymentDto>
        {
            new() { LeaseId = lease.Id, Amount = rent, Status = "Completed" },
            new() { LeaseId = lease.Id, Amount = rent, Status = "Processing" }
        };

        RentCalculator.GetCurrentBillingPeriodRent(lease, payments, start.AddDays(-1)).Should().BeNull();
        var paid = RentCalculator.GetCurrentBillingPeriodRent(lease, payments, start.AddDays(cycleDays - 1))!;
        paid.Expected.Should().Be(rent);
        paid.Collected.Should().Be(rent);
        paid.Due.Should().Be(0m);
        paid.NextUnpaidDueDate.Should().Be(DateOnly.FromDateTime(start.AddDays(cycleDays)));

        var next = RentCalculator.GetCurrentBillingPeriodRent(lease, payments, start.AddDays(cycleDays))!;
        next.Expected.Should().Be(rent);
        next.Collected.Should().Be(0m);
        next.Due.Should().Be(rent);
        next.NextUnpaidDueDate.Should().Be(DateOnly.FromDateTime(start.AddDays(cycleDays)));

        var dueToday = RentCalculator.GetCurrentBillingPeriodRent(lease, payments, start)!;
        dueToday.NextUnpaidDueDate.Should().Be(DateOnly.FromDateTime(start.AddDays(cycleDays)));

        payments[0].Amount = rent * 2;
        var prepaid = RentCalculator.GetCurrentBillingPeriodRent(lease, payments, start)!;
        DateOnly? expectedNextDue = frequency == "Weekly" ? DateOnly.FromDateTime(start.AddDays(14)) : null;
        prepaid.NextUnpaidDueDate.Should().Be(expectedNextDue);
        prepaid.PaidInFull.Should().Be(expectedNextDue is null);

        lease.EndDate = start.AddDays(cycleDays - 1);
        RentCalculator.GetCurrentBillingPeriodRent(lease, payments, start)!.PaidInFull.Should().BeTrue();
    }

    [Theory]
    [InlineData(6, 1190, 0, 1190, false)]
    [InlineData(7, 0, 1190, 1190, true)]
    [InlineData(9, 0, 1190, 1190, true)]
    public void RentBalance_MovesCurrentInstallmentToOverdueOnlyAfterGracePeriod(
        int augustDay,
        decimal expectedCurrentMonthRentDue,
        decimal expectedOverdue,
        decimal expectedRentDue,
        bool expectedIsOverdue)
    {
        var today = new DateTime(2026, 8, augustDay);
        var lease = ActiveMonthlyLease(new DateTime(2026, 7, 1), new DateTime(2027, 6, 30), 1_190m);
        lease.RentDueDay = 1;
        lease.Fees =
        [
            new LeaseFeeDto { Id = 10, LeaseId = lease.Id, IsLateFee = true, AppliedAfterDays = 5 }
        ];
        var payments = new List<LoadPaymentDto>
        {
            new() { LeaseId = lease.Id, Amount = 1_190m, Status = "Completed", PaymentDate = new DateTime(2026, 7, 1) }
        };

        var balance = RentCalculator.GetRentBalance(lease, payments, today: today);

        balance.CurrentMonthRentDue.Should().Be(expectedCurrentMonthRentDue);
        balance.OverdueAmount.Should().Be(expectedOverdue);
        balance.RentDue.Should().Be(expectedRentDue);
        balance.IsOverdue.Should().Be(expectedIsOverdue);
        RentCalculator.CalculateOverdueForLease(lease, payments, today: today).Should().Be(expectedOverdue);
        RentCalculator.GetAmountDueNow(lease, payments, today: today).Should().Be(expectedRentDue);
    }

    [Fact]
    public void RentBalance_AllocatesCreditsOldestFirst_AndNeverCountsFeesOrDepositsAsRent()
    {
        var today = new DateTime(2026, 8, 6);
        var lease = ActiveMonthlyLease(new DateTime(2026, 6, 1), new DateTime(2027, 5, 31), 1_000m);
        lease.RentDueDay = 1;
        lease.Fees =
        [
            new LeaseFeeDto { Id = 10, LeaseId = lease.Id, IsLateFee = true, AppliedAfterDays = 5 }
        ];
        var payments = new List<LoadPaymentDto>
        {
            new() { LeaseId = lease.Id, Amount = 1_500m, Status = "Completed" },
            new() { LeaseId = lease.Id, Amount = 500m, Status = "Completed", FeeId = 44 },
            new() { LeaseId = lease.Id, Amount = 500m, Status = "Completed", DepositId = 55 },
            new() { LeaseId = lease.Id, Amount = 500m, Status = "Failed" }
        };

        var balance = RentCalculator.GetRentBalance(lease, payments, today: today);

        balance.PriorPeriodOverdueRent.Should().Be(500m);
        balance.CurrentMonthRentDue.Should().Be(1_000m);
        balance.OverdueAmount.Should().Be(500m);
        balance.RentDue.Should().Be(1_500m);
        balance.IsOverdue.Should().BeTrue("unpaid prior periods are always overdue, including during current-month grace");
        balance.OldestOverdueRentDueDate.Should().Be(new DateTime(2026, 7, 1));
    }

    [Fact]
    public void RentBalance_OldestOverdueRentDueDate_SkipsPaidAndInGraceInstallments()
    {
        var lease = ActiveMonthlyLease(new DateTime(2026, 6, 1), new DateTime(2027, 5, 31), 1_000m);
        lease.RentDueDay = 1;
        lease.Fees =
        [
            new LeaseFeeDto { Id = 10, LeaseId = lease.Id, IsLateFee = true, AppliedAfterDays = 5 }
        ];
        var payments = new List<LoadPaymentDto>
        {
            new() { LeaseId = lease.Id, Amount = 1_000m, Status = "Completed" }
        };

        var balance = RentCalculator.GetRentBalance(lease, payments, today: new DateTime(2026, 8, 4));

        balance.OverdueAmount.Should().Be(1_000m);
        balance.OldestOverdueRentDueDate.Should().Be(new DateTime(2026, 7, 1));
    }

    [Theory]
    [InlineData(1_000, 0)]
    [InlineData(1_500, 500)]
    [InlineData(2_000, 1_000)]
    public void CollectedForPeriod_AllocatesFinalizedRentCreditsToOldestMonthsFirst(
        decimal paymentAmount,
        decimal expectedAugustCollection)
    {
        var lease = ActiveMonthlyLease(new DateTime(2026, 7, 1), new DateTime(2027, 6, 30), 1_000m);
        var payments = new List<LoadPaymentDto>
        {
            new()
            {
                LeaseId = lease.Id,
                Amount = paymentAmount,
                Status = "Completed",
                PaymentDate = new DateTime(2026, 8, 15)
            }
        };

        var collectedForAugust = RentCalculator.CollectedForPeriod(
            lease,
            payments,
            new DateTime(2026, 8, 1),
            new DateTime(2026, 9, 1));

        collectedForAugust.Should().Be(expectedAugustCollection,
            "a payment received in August must first satisfy July's overdue installment");
    }

    [Fact]
    public void RentRecordDto_ExposesCanonicalRentDueFields()
    {
        typeof(brownstone_hub_api.Dtos.RentCollection.RentRecordDto).GetProperty("RentDue").Should().NotBeNull();
        typeof(brownstone_hub_api.Dtos.RentCollection.RentRecordDto).GetProperty("RentDueIsOverdue").Should().NotBeNull();
        typeof(brownstone_hub_api.Dtos.RentCollection.RentRecordDto).GetProperty("OldestOverdueRentDueDate").Should().NotBeNull();
    }

    [Fact]
    public void CurrentMonthRentDue_SeparatesThisMonthsRentFromOlderOverdueRent()
    {
        var today = new DateTime(2026, 8, 15);
        var lease = ActiveMonthlyLease(today.AddMonths(-2), today.AddMonths(10), 1_190m);
        lease.RentDueDay = today.Day;

        var currentRentDue = RentCalculator.GetCurrentMonthRentDue(lease, [], today: today);
        var priorOverdueRent = RentCalculator.GetPriorPeriodOverdueRent(lease, [], today: today);

        currentRentDue.Should().Be(1_190m);
        priorOverdueRent.Should().BeGreaterThan(0m);
        var overdueIncludingCurrentPeriod = RentCalculator.CalculateOverdueForLease(lease, [], today: today);
        var currentDueDate = new DateTime(today.Year, today.Month, lease.RentDueDay!.Value);
        priorOverdueRent.Should().Be(today > currentDueDate
            ? overdueIncludingCurrentPeriod - currentRentDue
            : overdueIncludingCurrentPeriod);
    }

    [Fact]
    public void CurrentMonthRentDue_IsZeroWhenRentIsPaidThroughThisMonth()
    {
        var today = DateTime.Today;
        var lease = ActiveMonthlyLease(today.AddMonths(-2), today.AddMonths(10), 1_190m);
        var currentDueDate = new DateTime(today.Year, today.Month, lease.RentDueDay!.Value);
        var rentPaidThroughCurrentMonth = RentCalculator.CalculateOverdueForLease(lease, []);
        if (today <= currentDueDate)
            rentPaidThroughCurrentMonth += lease.RentAmount!.Value;
        var payments = new List<LoadPaymentDto>
        {
            new()
            {
                LeaseId = lease.Id,
                Amount = rentPaidThroughCurrentMonth,
                PaymentDate = today,
                Status = "Completed"
            }
        };

        RentCalculator.GetCurrentMonthRentDue(lease, payments).Should().Be(0m);
        RentCalculator.GetPriorPeriodOverdueRent(lease, payments).Should().Be(0m);
    }

    [Fact]
    public void CurrentMonthRentIsOverdue_OnlyAfterConfiguredGracePeriod()
    {
        var graceBoundary = new DateTime(2026, 8, 6);
        var dueDay = 1;
        var lease = ActiveMonthlyLease(graceBoundary.AddMonths(-2), graceBoundary.AddMonths(10), 1_190m);
        lease.RentDueDay = dueDay;
        lease.Fees =
        [
            new LeaseFeeDto
            {
                Id = 10,
                LeaseId = lease.Id,
                Name = "Late Fee",
                IsLateFee = true,
                LateFeeType = "OneTime",
                AppliedAfterDays = 5
            }
        ];

        RentCalculator.IsCurrentMonthRentOverdue(lease, [], today: graceBoundary).Should().BeFalse();
        RentCalculator.IsCurrentMonthRentOverdue(lease, [], today: graceBoundary.AddDays(1)).Should().BeTrue();
        RentCalculator.GetCurrentMonthRentDueDate(lease, today: graceBoundary).Should().Be(new DateTime(graceBoundary.Year, graceBoundary.Month, dueDay));
    }

    [Fact]
    public void PreviousCalendarMonthInstallment_StillHonorsGracePeriodAcrossMonthBoundary()
    {
        var lease = ActiveMonthlyLease(new DateTime(2026, 7, 31), new DateTime(2027, 7, 30), 1_190m);
        lease.RentDueDay = 31;
        lease.Fees =
        [
            new LeaseFeeDto
            {
                Id = 11,
                LeaseId = lease.Id,
                Name = "Late Fee",
                IsLateFee = true,
                LateFeeType = "OneTime",
                AppliedAfterDays = 5
            }
        ];

        var withinGrace = RentCalculator.GetRentBalance(lease, [], today: new DateTime(2026, 8, 4));
        var afterGrace = RentCalculator.GetRentBalance(lease, [], today: new DateTime(2026, 8, 6));

        withinGrace.RentDue.Should().Be(1_190m);
        withinGrace.OverdueAmount.Should().Be(0m);
        withinGrace.IsOverdue.Should().BeFalse();
        afterGrace.RentDue.Should().Be(1_190m);
        afterGrace.OverdueAmount.Should().Be(1_190m);
        afterGrace.IsOverdue.Should().BeTrue();
    }

    [Fact]
    public void CurrentMonthRentIsOverdue_RemainsFalseDuringConfiguredGracePeriod()
    {
        var today = new DateTime(2026, 8, 4);
        var lease = ActiveMonthlyLease(today.AddMonths(-2), today.AddMonths(10), 1_190m);
        lease.RentDueDay = 1;
        lease.Fees =
        [
            new LeaseFeeDto
            {
                Id = 10,
                LeaseId = lease.Id,
                Name = "Late Fee",
                IsLateFee = true,
                LateFeeType = "OneTime",
                AppliedAfterDays = 5
            }
        ];

        RentCalculator.IsCurrentMonthRentOverdue(lease, [], today: today).Should().BeFalse();
    }

    [Fact]
    public void CurrentMonthRentIsOverdue_UsesEarliestConfiguredLateFeeThreshold()
    {
        var today = new DateTime(2026, 8, 4);
        var lease = ActiveMonthlyLease(today.AddMonths(-2), today.AddMonths(10), 1_190m);
        lease.RentDueDay = 1;
        lease.Fees =
        [
            new LeaseFeeDto { Id = 10, LeaseId = lease.Id, Name = "One-time Late Fee", IsLateFee = true, AppliedAfterDays = 5 },
            new LeaseFeeDto { Id = 11, LeaseId = lease.Id, Name = "Daily Late Fee", IsLateFee = true, StartingAfterDays = 2 }
        ];

        RentCalculator.IsCurrentMonthRentOverdue(lease, [], today: today).Should().BeTrue();
    }

    [Fact]
    public void UnpaidFeeBalances_LossAndRecoveryRemainOnTheirFeeEvenWithSharedIntent()
    {
        var lease = ActiveMonthlyLease(DateTime.Today.AddMonths(-2), DateTime.Today.AddMonths(10), 1190m);
        lease.Fees =
        [
            new LeaseFeeDto { Id = 11, LeaseId = lease.Id, Name = "Pet", Amount = 100m },
            new LeaseFeeDto { Id = 12, LeaseId = lease.Id, Name = "Late", Amount = 50m }
        ];
        var payments = new List<LoadPaymentDto>
        {
            new() { LeaseId = lease.Id, FeeId = 11, Amount = 100m, Status = "Disputed", StripePaymentIntentId = "pi_x" },
            new() { LeaseId = lease.Id, FeeId = 12, Amount = -30m, Status = "Completed", StripePaymentIntentId = "pi_x", Method = "Stripe loss adjustment" },
            new() { LeaseId = lease.Id, FeeId = 12, Amount = 10m, Status = "Completed", StripePaymentIntentId = "pi_x", Method = "Stripe dispute recovery adjustment" }
        };
        var balances = RentCalculator.GetUnpaidFeeBalances(lease, payments);
        balances.Single(x => x.FeeId == 11).AmountDue.Should().Be(100m);
        balances.Single(x => x.FeeId == 12).AmountDue.Should().Be(50m);
    }

    [Fact]
    public void UnpaidFeeBalances_AreItemizedAndSubtractOnlyCreditingPayments()
    {
        var lease = ActiveMonthlyLease(DateTime.Today.AddMonths(-2), DateTime.Today.AddMonths(10), 1_190m);
        lease.Fees =
        [
            new LeaseFeeDto { Id = 11, LeaseId = lease.Id, Name = "Late Fee", Amount = 75m, DueDate = DateTime.Today.AddDays(-5) },
            new LeaseFeeDto { Id = 12, LeaseId = lease.Id, Name = "Pet Fee", Amount = 200m, DueDate = DateTime.Today.AddDays(5) }
        ];
        var payments = new List<LoadPaymentDto>
        {
            new() { LeaseId = lease.Id, FeeId = 11, Amount = 25m, Status = "Completed" },
            new() { LeaseId = lease.Id, FeeId = 12, Amount = 200m, Status = "Failed" }
        };

        var balances = RentCalculator.GetUnpaidFeeBalances(lease, payments);

        balances.Should().SatisfyRespectively(
            lateFee =>
            {
                lateFee.Name.Should().Be("Late Fee");
                lateFee.AmountDue.Should().Be(50m);
            },
            petFee =>
            {
                petFee.Name.Should().Be("Pet Fee");
                petFee.AmountDue.Should().Be(200m);
            });
    }

    private static LoadLeaseDto ActiveMonthlyLease(DateTime start, DateTime end, decimal rent) => new()
    {
        Id = 801,
        IsActive = true,
        StartDate = start,
        EndDate = end,
        RentAmount = rent,
        RentDueDay = Math.Min(DateTime.Today.Day, 15),
        RentFrequency = "Monthly"
    };
}
