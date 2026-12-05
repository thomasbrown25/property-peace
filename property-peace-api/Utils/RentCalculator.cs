using System;
using System.Collections.Generic;
using System.Linq;
using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Dtos.RentCollection;
using brownstone_hub_api.Enums;
using Microsoft.EntityFrameworkCore;
using brownstone_hub_api.Utils;

namespace brownstone_hub_api.Utils
{
    public static class RentCalculator
    {
        /// <summary>Normalizes a rent installment to its monthly equivalent for rent-roll reporting.</summary>
        public static decimal MonthlyEquivalent(decimal? rentAmount, string? rentFrequency) => (rentAmount ?? 0m) *
            (rentFrequency?.Trim().ToLowerInvariant() switch
            {
                "daily" => 365m / 12m,
                "weekly" => 52m / 12m,
                "biweekly" or "bi-weekly" or "fortnightly" => 26m / 12m,
                "yearly" or "annually" => 1m / 12m,
                _ => 1m
            });

        public sealed record RentBalanceProjection(
            decimal CurrentMonthRentDue,
            decimal PriorPeriodOverdueRent,
            decimal OverdueAmount,
            decimal RentDue,
            bool IsOverdue,
            DateTime? CurrentMonthRentDueDate,
            DateTime? OldestOverdueRentDueDate);

        private static readonly HashSet<string> BalanceCreditingStatuses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Completed",
            "Paid"
        };

        private static IEnumerable<LoadPaymentDto> BalanceCreditingPayments(IEnumerable<LoadPaymentDto>? payments)
        {
            return payments?.Where(p => BalanceCreditingStatuses.Contains(p.Status ?? string.Empty)) ?? [];
        }

        private static IEnumerable<LoadPaymentDto> RentBalanceCreditingPayments(IEnumerable<LoadPaymentDto>? payments) =>
            BalanceCreditingPayments(payments).Where(payment => !payment.FeeId.HasValue && !payment.DepositId.HasValue);

        private static DateTime ResolveToday(string? timezone, DateTime? today) => today?.Date
            ?? (string.IsNullOrWhiteSpace(timezone) ? DateTime.Today : TimezoneHelper.GetLocalToday(timezone));

        private static int GetGraceDays(LoadLeaseDto lease) => lease.Fees?
            .Where(fee => fee.IsLateFee)
            .Select(fee => fee.AppliedAfterDays ?? fee.StartingAfterDays)
            .Where(days => days.HasValue)
            .Select(days => Math.Max(days!.Value, 0))
            .DefaultIfEmpty(0)
            .Min() ?? 0;

        public static List<RentFeeBalanceDto> GetUnpaidFeeBalances(LoadLeaseDto lease, IEnumerable<LoadPaymentDto>? payments)
        {
            var feeRows = payments?.Where(p => p.LeaseId == lease.Id && p.FeeId.HasValue).ToList() ?? [];
            var adjustments = feeRows.Where(p => BalanceCreditingStatuses.Contains(p.Status ?? string.Empty)
                && p.Method is "Stripe loss adjustment" or "Stripe dispute recovery adjustment").ToList();
            var creditedByFee = feeRows.Where(p => BalanceCreditingStatuses.Contains(p.Status ?? string.Empty)
                    || (p.Status is "Refunded" or "PartiallyRefunded" or "Disputed"
                        && p.Amount > 0 && p.StripePaymentIntentId != null
                        && adjustments.Any(a => a.FeeId == p.FeeId
                            && a.StripePaymentIntentId == p.StripePaymentIntentId)))
                .GroupBy(p => p.FeeId!.Value)
                .ToDictionary(group => group.Key, group => Math.Max(0m, group.Sum(p => p.Amount)));

            return (lease.Fees ?? [])
                .Select(fee => new RentFeeBalanceDto
                {
                    FeeId = fee.Id,
                    Name = string.IsNullOrWhiteSpace(fee.Name) ? "Fee" : fee.Name.Trim(),
                    AmountDue = Math.Max(0m, fee.Amount - creditedByFee.GetValueOrDefault(fee.Id)),
                    DueDate = fee.DueDate
                })
                .Where(fee => fee.AmountDue > 0m)
                .OrderBy(fee => fee.DueDate)
                .ThenBy(fee => fee.Name)
                .ToList();
        }

        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

        /// <summary>
        /// Gets the actual day of month for a given year/month based on RentDueDay.
        /// If RentDueDay is -1, returns the last day of the month.
        /// Otherwise, returns RentDueDay (clamped to valid range for the month).
        /// </summary>
        private static int GetActualDayOfMonth(int? rentDueDay, int year, int month)
        {
            if (!rentDueDay.HasValue)
                return 1; // Default to 1st if not set

            // -1 represents "last day of month"
            if (rentDueDay.Value == -1)
            {
                return DateTime.DaysInMonth(year, month);
            }

            // Clamp to valid range for the month
            var daysInMonth = DateTime.DaysInMonth(year, month);
            return Math.Min(rentDueDay.Value, daysInMonth);
        }

        // total expected rent between [from, to) (to is exclusive)
        public static decimal TotalExpected(List<LoadLeaseDto> leases, DateTime from, DateTime to)
        {
            decimal total = 0m;
            foreach (var l in leases)
                total += ExpectedForLease(l, from, to);
            return Math.Round(total, 2, MidpointRounding.ToEven);
        }

        /// <summary>Rent expected and collected in the active billing period, with unpaid rent through that period.</summary>
        public static BillingPeriodRentDto? GetCurrentBillingPeriodRent(LoadLeaseDto lease, IEnumerable<LoadPaymentDto> payments, DateTime today)
        {
            today = today.Date;
            if (!lease.IsActive || lease.StartDate is not { } start || lease.EndDate is not { } end ||
                lease.RentAmount is not > 0m || today < start.Date || today > end.Date)
                return null;

            start = start.Date;
            var endExclusive = end.Date.AddDays(1);
            var frequency = (lease.RentFrequency ?? "Monthly").Trim().ToLowerInvariant();
            var cycleDays = frequency switch
            {
                "daily" => 1,
                "weekly" => 7,
                "biweekly" or "bi-weekly" or "fortnightly" => 14,
                _ => 0
            };
            var cycleMonths = frequency switch
            {
                "quarterly" => 3,
                "yearly" or "annually" => 12,
                _ => 0
            };

            decimal expected;
            decimal priorExpected;
            string period;
            var cycleIndex = 0;
            if (cycleDays > 0)
            {
                cycleIndex = (today - start).Days / cycleDays;
                var nextCycle = (cycleIndex + 1) * cycleDays;
                expected = lease.RentAmount.Value * (Min(start.AddDays(nextCycle), endExclusive) - start).Days / cycleDays;
                priorExpected = lease.RentAmount.Value * (nextCycle / cycleDays - 1);
                period = cycleDays == 7 ? "week" : cycleDays == 1 ? "day" : "billing period";
            }
            else if (cycleMonths > 0)
            {
                var elapsedMonths = (today.Year - start.Year) * 12 + today.Month - start.Month;
                cycleIndex = elapsedMonths / cycleMonths;
                if (start.AddMonths(cycleIndex * cycleMonths) > today) cycleIndex--;
                var periodStart = start.AddMonths(cycleIndex * cycleMonths);
                var periodEnd = start.AddMonths((cycleIndex + 1) * cycleMonths);
                expected = lease.RentAmount.Value * (cycleIndex + (decimal)(Min(periodEnd, endExclusive) - periodStart).Days / (periodEnd - periodStart).Days);
                priorExpected = lease.RentAmount.Value * cycleIndex;
                period = cycleMonths == 12 ? "year" : "quarter";
            }
            else
            {
                var month = new DateTime(today.Year, today.Month, 1);
                expected = ExpectedForLease(lease, start, month.AddMonths(1));
                priorExpected = ExpectedForLease(lease, start, month);
                period = "month";
            }

            var credits = RentBalanceCreditingPayments(payments).Where(payment => payment.LeaseId == lease.Id).Sum(payment => payment.Amount);
            var totalExpected = Math.Round(expected, 2, MidpointRounding.ToEven);
            var prior = Math.Round(priorExpected, 2, MidpointRounding.ToEven);
            var periodExpected = totalExpected - prior;
            var periodCollected = Math.Clamp(credits - prior, 0m, periodExpected);
            DateOnly? nextUnpaidDueDate = null;
            var paidInFull = false;
            if (period == "month")
                (nextUnpaidDueDate, paidInFull) = FindNextUnpaidMonthlyDueDate(lease, start, endExclusive, today, priorExpected, credits);
            else if (cycleDays >= 7 || cycleMonths == 12)
                (nextUnpaidDueDate, paidInFull) = FindNextUnpaidBillingDueDate(start, endExclusive, today, cycleIndex, cycleDays, cycleMonths, lease.RentAmount.Value, credits);
            return new(period, periodExpected, periodCollected, Math.Max(0m, totalExpected - credits), nextUnpaidDueDate, paidInFull);
        }

        private static (DateOnly? DueDate, bool PaidInFull) FindNextUnpaidMonthlyDueDate(LoadLeaseDto lease, DateTime start, DateTime endExclusive,
            DateTime today, decimal expectedThroughMonth, decimal credits)
        {
            var currentMonth = new DateTime(today.Year, today.Month, 1);
            for (var month = currentMonth; month < endExclusive; month = month.AddMonths(1))
            {
                expectedThroughMonth += ExpectedForLease(lease, month, month.AddMonths(1));
                var dueDate = month == currentMonth && today == start
                    ? start
                    : month.AddDays(GetActualDayOfMonth(lease.RentDueDay, month.Year, month.Month) - 1);
                if (dueDate >= today && dueDate < endExclusive && credits < Math.Round(expectedThroughMonth, 2, MidpointRounding.ToEven))
                    return (DateOnly.FromDateTime(dueDate), false);
            }

            return (null, credits >= Math.Round(expectedThroughMonth, 2, MidpointRounding.ToEven));
        }

        private static (DateOnly? DueDate, bool PaidInFull) FindNextUnpaidBillingDueDate(DateTime start, DateTime endExclusive, DateTime today,
            int cycleIndex, int cycleDays, int cycleMonths, decimal rent, decimal credits)
        {
            DateTime CycleStart(int index) => cycleDays > 0 ? start.AddDays(index * cycleDays) : start.AddMonths(index * cycleMonths);

            var expectedThroughDueDate = 0m;
            for (var dueDate = CycleStart(cycleIndex); dueDate < endExclusive; dueDate = CycleStart(++cycleIndex))
            {
                var nextCycle = CycleStart(cycleIndex + 1);
                var fraction = (decimal)(Min(nextCycle, endExclusive) - dueDate).Days / (nextCycle - dueDate).Days;
                expectedThroughDueDate = Math.Round(rent * (cycleIndex + fraction), 2, MidpointRounding.ToEven);
                if (dueDate >= today && credits < expectedThroughDueDate) return (DateOnly.FromDateTime(dueDate), false);
            }

            return (null, credits >= expectedThroughDueDate);
        }

        // expected rent for a single lease over [from, to) with day-accurate proration
        public static decimal ExpectedForLease(LoadLeaseDto lease, DateTime from, DateTime to)
        {
            if (!lease.IsActive || !lease.RentAmount.HasValue || lease.RentAmount <= 0 ||
                !lease.StartDate.HasValue || !lease.EndDate.HasValue) return 0m;

            // Normalize to dates; treat EndDate as inclusive in business terms
            var leaseStart = lease.StartDate.Value.Date;
            var leaseEndExcl = lease.EndDate.Value.Date.AddDays(1);

            // If no overlap, nothing due
            var start = Max(leaseStart, from.Date);
            var end = Min(leaseEndExcl, to.Date);
            var overlapDays = (end - start).TotalDays;
            if (overlapDays <= 0) return 0m;

            // Proration by frequency
            switch ((lease.RentFrequency ?? "Monthly").Trim().ToLowerInvariant())
            {
                case "monthly":
                    return ProrateMonthly(lease.RentAmount ?? 0m, start, end);

                case "weekly":
                    return (decimal)overlapDays * ((lease.RentAmount ?? 0m) / 7m);

                case "biweekly":
                case "bi-weekly":
                case "fortnightly":
                    return (decimal)overlapDays * ((lease.RentAmount ?? 0m) / 14m);

                case "yearly":
                case "annually":
                    return ProrateYearly(lease.RentAmount ?? 0m, start, end);

                case "daily":
                    return (decimal)overlapDays * (lease.RentAmount ?? 0m);

                default:
                    return ProrateMonthly(lease.RentAmount ?? 0m, start, end);
            }
        }

        /// <summary>
        /// Finalized rent credits allocated to a reporting period. Credits satisfy the
        /// lease's oldest expected rent first, so a payment received this month for an
        /// older delinquent installment remains attributed to that older period.
        /// </summary>
        public static decimal CollectedForPeriod(
            LoadLeaseDto lease,
            IEnumerable<LoadPaymentDto>? payments,
            DateTime from,
            DateTime to)
        {
            if (!lease.StartDate.HasValue || to.Date <= from.Date)
                return 0m;

            var expectedForPeriod = ExpectedForLease(lease, from, to);
            if (expectedForPeriod <= 0m)
                return 0m;

            var expectedBeforePeriod = ExpectedForLease(lease, lease.StartDate.Value.Date, from.Date);
            var finalizedRentCredits = RentBalanceCreditingPayments(payments)
                .Where(payment => payment.LeaseId == lease.Id)
                .Sum(payment => payment.Amount);
            return RentCreditForPeriod(finalizedRentCredits, expectedBeforePeriod, expectedForPeriod);
        }

        private static decimal RentCreditForPeriod(decimal totalCredits, decimal expectedBeforePeriod, decimal expectedForPeriod) =>
            Math.Round(Math.Clamp(totalCredits - expectedBeforePeriod, 0m, expectedForPeriod), 2, MidpointRounding.ToEven);

        /// <summary>
        /// Allocates each finalized rent payment to a reporting period using the same
        /// oldest-unpaid-first basis as <see cref="CollectedForPeriod"/>.
        /// </summary>
        public static IReadOnlyDictionary<long, decimal> AllocatedPaymentsForPeriod(
            LoadLeaseDto lease,
            IEnumerable<LoadPaymentDto>? payments,
            DateTime from,
            DateTime to)
        {
            var allocations = new Dictionary<long, decimal>();
            if (!lease.StartDate.HasValue || to.Date <= from.Date)
                return allocations;

            var expectedForPeriod = ExpectedForLease(lease, from, to);
            if (expectedForPeriod <= 0m)
                return allocations;

            var expectedBeforePeriod = ExpectedForLease(lease, lease.StartDate.Value.Date, from.Date);
            var totalCredits = 0m;
            var previousPeriodCredit = 0m;
            foreach (var payment in RentBalanceCreditingPayments(payments)
                .Where(payment => payment.LeaseId == lease.Id)
                .OrderBy(payment => payment.PaymentDate).ThenBy(payment => payment.Id))
            {
                totalCredits += payment.Amount;
                // A refund or loss can reverse an earlier allocation to this period.
                var periodCredit = RentCreditForPeriod(totalCredits, expectedBeforePeriod, expectedForPeriod);
                if (periodCredit != previousPeriodCredit)
                    allocations[payment.Id] = periodCredit - previousPeriodCredit;
                previousPeriodCredit = periodCredit;
            }

            return allocations;
        }

        /// <summary>Whether a fully settled reporting period was still short at its grace deadline.
        /// Uses the same oldest-first allocation as CollectedForPeriod and finalized rent only.</summary>
        public static bool PaidLateForPeriod(LoadLeaseDto lease, IEnumerable<LoadPaymentDto>? payments,
            DateTime from, DateTime to, DateTime today)
        {
            var expected = ExpectedForLease(lease, from, to);
            if (expected <= 0m || CollectedForPeriod(lease, payments, from, to) < expected)
                return false;

            var dueDay = GetActualDayOfMonth(lease.RentDueDay, from.Year, from.Month);
            var dueDate = new DateTime(from.Year, from.Month, dueDay);
            if (lease.StartDate.HasValue && lease.StartDate.Value.Date > dueDate)
                dueDate = lease.StartDate.Value.Date;
            var deadline = dueDate.AddDays(GetGraceDays(lease));
            if (today.Date <= deadline)
                return false;

            var requiredThroughPeriod = ExpectedForLease(lease, lease.StartDate!.Value.Date, from) + expected;
            var creditedByDeadline = RentBalanceCreditingPayments(payments)
                .Where(payment => payment.LeaseId == lease.Id
                    && (payment.CompletedAt ?? payment.PaymentDate).Date <= deadline)
                .Sum(payment => payment.Amount);
            return creditedByDeadline < requiredThroughPeriod;
        }

        // calculate total outstanding (expected - collected)
        public static decimal TotalOutstanding(List<LoadLeaseDto> leases, List<LoadPaymentDto> payments)
        {
            if (leases == null || leases.Count == 0) return 0m;

            var validLeases = leases.Where(l => l.StartDate.HasValue && l.EndDate.HasValue).ToList();
            if (validLeases.Count == 0) return 0m;

            var leaseStart = validLeases.Min(l => l.StartDate!.Value.Date);
            var leaseEndExcl = validLeases.Max(l => l.EndDate!.Value.Date.AddDays(1));

            var expected = TotalExpected(leases, leaseStart, leaseEndExcl);
            var collected = BalanceCreditingPayments(payments).Sum(p => p.Amount);

            return Math.Round(Math.Max(expected - collected, 0m), 2, MidpointRounding.ToEven);
        }

        // calculate outstanding for a single lease (expected for entire lease period - collected)
        public static decimal OutstandingForLease(LoadLeaseDto lease, List<LoadPaymentDto> payments)
        {
            if (lease == null || !lease.IsActive || !lease.StartDate.HasValue || !lease.EndDate.HasValue) return 0m;

            var leaseStart = lease.StartDate.Value.Date;
            var leaseEndExcl = lease.EndDate.Value.Date.AddDays(1);

            // Calculate expected rent for the entire lease period using proration
            var expected = ExpectedForLease(lease, leaseStart, leaseEndExcl);

            // Get total payments for this lease
            var collected = BalanceCreditingPayments(payments).Where(p => p.LeaseId == lease.Id).Sum(p => p.Amount);

            return Math.Round(Math.Max(expected - collected, 0m), 2, MidpointRounding.ToEven);
        }

        /// <summary>
        /// Calculates the overdue amount for a lease based on payments,
        /// prior months, and current month (if past due day).
        /// </summary>
        public static decimal CalculateOverdue(
            IEnumerable<LoadLeaseDto> leases,
            List<LoadPaymentDto> payments,
            string? timezone = null,
            DateTime? today = null) => leases.Sum(lease =>
                GetRentBalance(lease, payments, timezone, today).OverdueAmount);



        // determine rent status for a lease given payments
        public static ERentStatus GetStatus(
            LoadLeaseDto lease,
            List<LoadPaymentDto> payments,
            string? timezone = null,
            DateTime? today = null)
        {
            var localToday = ResolveToday(timezone, today);

            // If lease hasn't started yet, show as NotStarted regardless of IsActive
            if (!lease.StartDate.HasValue || lease.StartDate.Value.Date > localToday)
                return ERentStatus.NotStarted;

            // If lease is not active and has started, it's archived
            if (!lease.IsActive)
                return ERentStatus.Archived;

            if (!lease.StartDate.HasValue || !lease.EndDate.HasValue || !lease.RentAmount.HasValue || !lease.RentDueDay.HasValue)
                return ERentStatus.Archived;

            var balance = GetRentBalance(lease, payments, timezone, localToday);
            if (balance.IsOverdue)
                return ERentStatus.Overdue;
            return balance.RentDue > 0m ? ERentStatus.UpcomingDue : ERentStatus.UpToDate;
        }


        public static decimal CalculateOverdueForLease(
            LoadLeaseDto lease,
            List<LoadPaymentDto> payments,
            string? timezone = null,
            DateTime? today = null) => GetRentBalance(lease, payments, timezone, today).OverdueAmount;

        /// <summary>
        /// Canonical rent-only balance. Finalized rent credits are allocated to the oldest
        /// installment first. The current installment remains current through the complete
        /// configured grace days and moves to overdue only when localToday is later than the
        /// due date plus the earliest late-fee threshold.
        /// </summary>
        public static RentBalanceProjection GetRentBalance(
            LoadLeaseDto lease,
            List<LoadPaymentDto> payments,
            string? timezone = null,
            DateTime? today = null)
        {
            var localToday = ResolveToday(timezone, today);
            if (!lease.IsActive || !lease.StartDate.HasValue || !lease.EndDate.HasValue ||
                !lease.RentAmount.HasValue || lease.RentAmount.Value <= 0m || !lease.RentDueDay.HasValue ||
                lease.StartDate.Value.Date > localToday)
                return new(0m, 0m, 0m, 0m, false, null, null);

            var leaseStart = lease.StartDate.Value.Date;
            var leaseEnd = lease.EndDate.Value.Date;

            var firstDueDay = GetActualDayOfMonth(lease.RentDueDay, leaseStart.Year, leaseStart.Month);
            var firstDueDate = new DateTime(leaseStart.Year, leaseStart.Month, firstDueDay);
            if (firstDueDate < leaseStart)
            {
                var nextMonth = firstDueDate.AddMonths(1);
                firstDueDate = new DateTime(nextMonth.Year, nextMonth.Month,
                    GetActualDayOfMonth(lease.RentDueDay, nextMonth.Year, nextMonth.Month));
            }

            var rentCredits = RentBalanceCreditingPayments(payments)
                .Where(payment => payment.LeaseId == lease.Id)
                .Sum(payment => payment.Amount);
            var remainingCredits = rentCredits;
            var currentRentDue = 0m;
            var priorOverdue = 0m;
            var currentPeriodOverdue = 0m;
            DateTime? latestAccruedDueDate = null;
            DateTime? oldestOverdueRentDueDate = null;

            // Allocate finalized rent credits oldest-first, then classify each unpaid accrued
            // installment by its own grace deadline. Future installments are not yet rent due.
            for (var dueDate = firstDueDate;
                 dueDate <= localToday && dueDate <= leaseEnd;
                 dueDate = NextMonthlyDueDate(dueDate, lease.RentDueDay))
            {
                latestAccruedDueDate = dueDate;
                var appliedCredit = Math.Min(remainingCredits, lease.RentAmount.Value);
                var unpaid = Math.Max(lease.RentAmount.Value - appliedCredit, 0m);
                remainingCredits -= appliedCredit;
                if (unpaid <= 0m)
                    continue;

                if (localToday > dueDate.AddDays(GetGraceDays(lease)))
                {
                    oldestOverdueRentDueDate ??= dueDate;
                    if (dueDate.Year == localToday.Year && dueDate.Month == localToday.Month)
                        currentPeriodOverdue += unpaid;
                    else
                        priorOverdue += unpaid;
                }
                else
                {
                    currentRentDue += unpaid;
                }
            }

            var overdue = priorOverdue + currentPeriodOverdue;
            var rentDue = overdue + currentRentDue;

            return new(
                currentRentDue,
                priorOverdue,
                overdue,
                rentDue,
                overdue > 0m,
                latestAccruedDueDate,
                oldestOverdueRentDueDate);
        }

        private static DateTime NextMonthlyDueDate(DateTime dueDate, int? rentDueDay)
        {
            var nextMonth = dueDate.AddMonths(1);
            return new DateTime(nextMonth.Year, nextMonth.Month,
                GetActualDayOfMonth(rentDueDay, nextMonth.Year, nextMonth.Month));
        }

        public static AdvanceRentDto? GetNextMonthRent(LoadLeaseDto lease, List<LoadPaymentDto> payments, DateTime today)
        {
            if (!lease.IsActive || lease.StartDate is not { } start || lease.EndDate is not { } end ||
                today.Date < start.Date || today.Date > end.Date || lease.RentAmount is not > 0m ||
                lease.RentDueDay is null || !string.Equals(lease.RentFrequency?.Trim() ?? "Monthly", "Monthly", StringComparison.OrdinalIgnoreCase))
                return null;

            var nextMonth = new DateTime(today.Year, today.Month, 1).AddMonths(1);
            var dueDate = nextMonth.AddDays(GetActualDayOfMonth(lease.RentDueDay, nextMonth.Year, nextMonth.Month) - 1);
            if (dueDate > end.Date)
                return null;

            // Receipts credit installments oldest-first, including rent this month that
            // may still be upcoming when a landlord records an advance payment.
            var earlierRentDue = GetRentBalance(lease, payments, today: nextMonth.AddDays(-1)).RentDue;
            var throughNextMonth = GetRentBalance(lease, payments, today: dueDate).RentDue;
            var amount = throughNextMonth - earlierRentDue;
            return amount > 0m ? new AdvanceRentDto(DateOnly.FromDateTime(dueDate), amount, earlierRentDue) : null;
        }

        /// <summary>
        /// Current period rent amount that is "due" only when within 15 days of the next due date.
        /// Returns 0 if before the charge visibility window or if tenant has already paid through this period.
        /// </summary>
        public static decimal GetCurrentPeriodDueAmount(LoadLeaseDto lease, List<LoadPaymentDto> payments, string? timezone = null)
        {
            var today = string.IsNullOrWhiteSpace(timezone) ? DateTime.Today : TimezoneHelper.GetLocalToday(timezone);
            if (!lease.StartDate.HasValue || !lease.EndDate.HasValue || !lease.RentAmount.HasValue ||
                !lease.RentDueDay.HasValue || !lease.IsActive || lease.StartDate.Value > today)
                return 0m;

            var nextDueDate = CalculateNextDueDate(lease.StartDate.Value, lease.EndDate.Value, lease.RentDueDay, timezone);
            var chargeVisibleDate = nextDueDate.AddDays(-15);
            if (today < chargeVisibleDate)
                return 0m;

            var totalCollected = BalanceCreditingPayments(payments).Where(p => p.LeaseId == lease.Id).Sum(p => p.Amount);

            DateTime firstDueDate;
            var startMonthDueDay = GetActualDayOfMonth(lease.RentDueDay, lease.StartDate.Value.Year, lease.StartDate.Value.Month);
            if (startMonthDueDay == lease.StartDate.Value.Day)
                firstDueDate = lease.StartDate.Value;
            else
            {
                firstDueDate = new DateTime(lease.StartDate.Value.Year, lease.StartDate.Value.Month, startMonthDueDay);
                if (firstDueDate < lease.StartDate.Value)
                {
                    var nextMonthDueDay = GetActualDayOfMonth(lease.RentDueDay, firstDueDate.AddMonths(1).Year, firstDueDate.AddMonths(1).Month);
                    firstDueDate = new DateTime(firstDueDate.AddMonths(1).Year, firstDueDate.AddMonths(1).Month, nextMonthDueDay);
                }
            }

            if (today < firstDueDate || nextDueDate < firstDueDate)
                return 0m;

            // Number of periods from first due through the period whose due date is nextDueDate (inclusive)
            var periodsThroughNextDue = 1 + ((nextDueDate.Year - firstDueDate.Year) * 12) + nextDueDate.Month - firstDueDate.Month;
            if (periodsThroughNextDue < 0) periodsThroughNextDue = 0;
            var expectedThroughThisPeriod = periodsThroughNextDue * lease.RentAmount.Value;
            if (totalCollected >= expectedThroughThisPeriod)
                return 0m;

            return lease.RentAmount.Value;
        }

        /// <summary>
        /// Remaining rent for the due date in the current calendar month. This keeps the
        /// current month's rent separate from older overdue rent in payment summaries.
        /// </summary>
        public static decimal GetCurrentMonthRentDue(
            LoadLeaseDto lease,
            List<LoadPaymentDto> payments,
            string? timezone = null,
            DateTime? today = null) => GetRentBalance(lease, payments, timezone, today).CurrentMonthRentDue;

        public static DateTime? GetCurrentMonthRentDueDate(
            LoadLeaseDto lease,
            string? timezone = null,
            DateTime? today = null)
        {
            var localToday = ResolveToday(timezone, today);
            if (!lease.StartDate.HasValue || !lease.EndDate.HasValue || !lease.RentDueDay.HasValue ||
                !lease.RentAmount.HasValue || lease.RentAmount.Value <= 0m || !lease.IsActive ||
                lease.StartDate.Value.Date > localToday)
                return null;

            var dueDay = GetActualDayOfMonth(lease.RentDueDay, localToday.Year, localToday.Month);
            var dueDate = new DateTime(localToday.Year, localToday.Month, dueDay);
            return dueDate < lease.StartDate.Value.Date || dueDate > lease.EndDate.Value.Date ? null : dueDate;
        }

        public static bool IsCurrentMonthRentOverdue(
            LoadLeaseDto lease,
            List<LoadPaymentDto> payments,
            string? timezone = null,
            DateTime? today = null)
        {
            var balance = GetRentBalance(lease, payments, timezone, today);
            return balance.OverdueAmount > balance.PriorPeriodOverdueRent;
        }

        /// <summary>Unpaid rent from installments before the current calendar month.</summary>
        public static decimal GetPriorPeriodOverdueRent(
            LoadLeaseDto lease,
            List<LoadPaymentDto> payments,
            string? timezone = null,
            DateTime? today = null) => GetRentBalance(lease, payments, timezone, today).PriorPeriodOverdueRent;

        /// <summary>Total accrued rent balance, excluding fees and deposits.</summary>
        public static decimal GetAmountDueNow(
            LoadLeaseDto lease,
            List<LoadPaymentDto> payments,
            string? timezone = null,
            DateTime? today = null) => GetRentBalance(lease, payments, timezone, today).RentDue;




        private static decimal ProrateMonthly(decimal monthlyRent, DateTime start, DateTime endExcl)
        {
            decimal sum = 0m;
            var cursor = new DateTime(start.Year, start.Month, 1);
            while (cursor < endExcl)
            {
                var monthStart = Max(cursor, start);
                var monthEndExcl = Min(cursor.AddMonths(1), endExcl);

                var daysInMonth = DateTime.DaysInMonth(cursor.Year, cursor.Month);
                var daysCovered = (monthEndExcl - monthStart).TotalDays;

                if (daysCovered > 0)
                    sum += monthlyRent * (decimal)daysCovered / daysInMonth;

                cursor = cursor.AddMonths(1);
            }
            return sum;
        }

        public static DateTime CalculateNextDueDate(DateTime leaseStart, DateTime leaseEnd, int? rentDueDay, string? timezone = null)
        {
            var today = string.IsNullOrWhiteSpace(timezone) ? DateTime.Today : TimezoneHelper.GetLocalToday(timezone);

            // If lease hasn't started yet → first due date
            if (today < leaseStart)
            {
                var startMonthDueDay = GetActualDayOfMonth(rentDueDay, leaseStart.Year, leaseStart.Month);
                var firstDue = new DateTime(leaseStart.Year, leaseStart.Month, startMonthDueDay);
                if (firstDue < leaseStart)
                {
                    // Move to next month
                    var nextMonthDueDay = GetActualDayOfMonth(rentDueDay, firstDue.AddMonths(1).Year, firstDue.AddMonths(1).Month);
                    return new DateTime(firstDue.AddMonths(1).Year, firstDue.AddMonths(1).Month, nextMonthDueDay);
                }
                return firstDue;
            }

            // Start with this month's due date
            var thisMonthDueDay = GetActualDayOfMonth(rentDueDay, today.Year, today.Month);
            var candidate = new DateTime(today.Year, today.Month, thisMonthDueDay);

            // If due date already passed this month → push to next month
            if (today > candidate)
            {
                var nextMonthDueDay = GetActualDayOfMonth(rentDueDay, candidate.AddMonths(1).Year, candidate.AddMonths(1).Month);
                candidate = new DateTime(candidate.AddMonths(1).Year, candidate.AddMonths(1).Month, nextMonthDueDay);
            }

            // If it goes beyond lease end → cap at lease end
            if (candidate > leaseEnd)
                return leaseEnd;

            return candidate;
        }


        private static decimal ProrateYearly(decimal annualRent, DateTime start, DateTime endExcl)
        {
            decimal sum = 0m;
            var cursor = new DateTime(start.Year, 1, 1);
            while (cursor < endExcl)
            {
                var yearStart = Max(cursor, start);
                var yearEndExcl = Min(cursor.AddYears(1), endExcl);

                var daysInYear = DateTime.IsLeapYear(cursor.Year) ? 366m : 365m;
                var daysCovered = (yearEndExcl - yearStart).TotalDays;

                if (daysCovered > 0)
                    sum += annualRent * (decimal)daysCovered / daysInYear;

                cursor = cursor.AddYears(1);
            }
            return sum;
        }

        /// <summary>
        /// Gets the outstanding balance for a tenant based on tenantId + leaseId.
        /// </summary>
        public static async Task<decimal> GetOutstandingForTenantAsync(
            DataContext context,
            long? leaseId)
        {
            if (leaseId == null) return 0m;

            // Load lease
            var lease = await context.Leases
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == leaseId.Value);

            if (lease == null || lease.IsDeleted || !lease.RentAmount.HasValue || lease.RentAmount <= 0 ||
                !lease.StartDate.HasValue || !lease.EndDate.HasValue)
                return 0m;

            // Load payments for this lease
            var payments = await context.Payments
                .AsNoTracking()
                .Where(p => p.LeaseId == leaseId.Value
                    && (p.Status == "Completed" || p.Status == "PartiallyRefunded"
                        || p.Status == "Refunded" || p.Status == "Disputed")
                    && p.FeeId == null
                    && p.DepositId == null)
                .Select(p => new LoadPaymentDto
                {
                    Id = p.Id,
                    LeaseId = p.LeaseId,
                    Amount = p.Amount,
                    PaymentDate = p.PaymentDate
                })
                .ToListAsync();

            // Expected rent from start until today
            var today = DateTime.Today;
            var expected = ExpectedForLease(new LoadLeaseDto
            {
                Id = lease.Id,
                StartDate = lease.StartDate,
                EndDate = lease.EndDate,
                RentAmount = lease.RentAmount,
                RentFrequency = lease.RentFrequency,
                IsActive = !lease.IsDeleted
            }, lease.StartDate.Value, today);

            // Total paid
            var paid = payments.Sum(p => p.Amount);

            return Math.Max(expected - paid, 0m);
        }

        public static decimal GetOutstandingForLease(LoadLeaseDto lease, List<LoadPaymentDto> payments)
        {
            if (lease == null || !lease.StartDate.HasValue || !lease.EndDate.HasValue || !lease.RentAmount.HasValue)
                return 0;

            var today = DateTime.Today;

            // Figure out how many billing periods have elapsed since lease start
            int monthsElapsed = ((today.Year - lease.StartDate.Value.Year) * 12) + today.Month - lease.StartDate.Value.Month;

            if (monthsElapsed < 0) monthsElapsed = 0;

            // Expected rent depends on frequency
            decimal expected = lease.RentAmount.Value * monthsElapsed;

            // If lease ended already, cap the expected rent
            if (lease.EndDate.Value < today)
            {
                int totalMonths = ((lease.EndDate.Value.Year - lease.StartDate.Value.Year) * 12) + lease.EndDate.Value.Month - lease.StartDate.Value.Month + 1;
                expected = lease.RentAmount.Value * totalMonths;
            }

            // Payments received
            decimal collected = BalanceCreditingPayments(payments).Sum(p => p.Amount);

            // Outstanding balance
            return Math.Max(expected - collected, 0);
        }

        /// <summary>
        /// Returns the ordered list of rent due dates for a lease from first due through lease end.
        /// Used to pair rent payments with due dates for on-time/late classification.
        /// </summary>
        public static List<DateTime> GetRentDueDatesForLease(DateTime startDate, DateTime endDate, int? rentDueDay)
        {
            if (!rentDueDay.HasValue) return [];
            var startMonthDueDay = GetActualDayOfMonth(rentDueDay, startDate.Year, startDate.Month);
            DateTime firstDueDate;
            if (startMonthDueDay == startDate.Day)
            {
                firstDueDate = startDate.Date;
            }
            else
            {
                firstDueDate = new DateTime(startDate.Year, startDate.Month, startMonthDueDay);
                if (firstDueDate < startDate)
                {
                    var nextMonthDueDay = GetActualDayOfMonth(rentDueDay, firstDueDate.AddMonths(1).Year, firstDueDate.AddMonths(1).Month);
                    firstDueDate = new DateTime(firstDueDate.AddMonths(1).Year, firstDueDate.AddMonths(1).Month, nextMonthDueDay);
                }
            }
            var dueDates = new List<DateTime>();
            var cursor = firstDueDate;
            var endDateDate = endDate.Date;
            while (cursor <= endDateDate)
            {
                dueDates.Add(cursor);
                var nextMonthDueDay = GetActualDayOfMonth(rentDueDay, cursor.AddMonths(1).Year, cursor.AddMonths(1).Month);
                cursor = new DateTime(cursor.AddMonths(1).Year, cursor.AddMonths(1).Month, nextMonthDueDay);
            }
            return dueDates;
        }
    }
}
