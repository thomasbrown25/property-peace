using brownstone_hub_api.Dtos.Tenant;
using brownstone_hub_api.Enums;

namespace brownstone_hub_api.Dtos.RentCollection
{
    public sealed record BillingPeriodRentDto(string Period, decimal Expected, decimal Collected, decimal Due, DateOnly? NextUnpaidDueDate, bool PaidInFull);
    public sealed record AdvanceRentDto(DateOnly DueDate, decimal Amount, decimal EarlierRentDue);

    public class RentRecordDto
    {
        public long Id { get; set; }
        public List<LoadTenantDto> Tenants { get; set; } = [];
        public string PropertyName { get; set; }
        public EPropertyType PropertyType { get; set; }
        public long PropertyId { get; set; }
        public string UnitName { get; set; }
        public decimal RentAmount { get; set; }
        /// <summary>Prorated rent expected for the selected calendar month.</summary>
        public decimal CurrentMonthExpected { get; set; }
        /// <summary>Finalized rent credits allocated to that month, not merely received in it.</summary>
        public decimal CurrentMonthCollected { get; set; }
        public decimal? CurrentBillingPeriodRentDue { get; set; }
        public BillingPeriodRentDto? CurrentBillingPeriod { get; set; }
        public AdvanceRentDto? NextMonthRent { get; set; }
        public decimal OverdueAmount { get; set; }
        /// <summary>Total accrued unpaid rent, with no fees or deposits.</summary>
        public decimal RentDue { get; set; }
        /// <summary>True when any part of RentDue is overdue.</summary>
        public bool RentDueIsOverdue { get; set; }
        /// <summary>Oldest unpaid installment that is past its configured grace period.</summary>
        public DateTime? OldestOverdueRentDueDate { get; set; }
        /// <summary>Remaining rent installment for the current calendar month.</summary>
        public decimal CurrentMonthRentDue { get; set; }
        /// <summary>Due date for the current calendar month's rent installment.</summary>
        public DateTime? CurrentMonthRentDueDate { get; set; }
        /// <summary>True when the current installment remains unpaid after its configured grace period.</summary>
        public bool CurrentMonthRentIsOverdue { get; set; }
        /// <summary>Selected period was fully paid, but not until after its due date and grace period.</summary>
        public bool PaidLateForMonth { get; set; }
        /// <summary>Overdue rent from periods before the current calendar month.</summary>
        public decimal PriorPeriodOverdueRent { get; set; }
        /// <summary>Outstanding lease fees, itemized separately from rent.</summary>
        public List<RentFeeBalanceDto> UnpaidFees { get; set; } = new();
        /// <summary>Total accrued unpaid rent. Alias of RentDue retained for compatibility.</summary>
        public decimal AmountDueNow { get; set; }
        public decimal CollectedLifetime { get; set; } // Total payments collected for this lease
        public decimal Outstanding { get; set; } // Total outstanding for entire lease period (expected - collected)
        public long LeaseId { get; set; }
        public DateTime DueDate { get; set; }
        public ERentStatus Status { get; set; } // Paid, Unpaid, Overdue
        public string? PropertyImageUrl { get; set; } // First property image URL, if available
        public DateTime? UpdatedAt { get; set; } // Lease last updated (for sorting)
        public int PaymentIssueCount { get; set; }
        public int ProcessingPaymentCount { get; set; }
        public DateTime? OldestProcessingPaymentDate { get; set; }
        public bool HasLongProcessingPayment { get; set; }
        public string? PaymentIssueSummary { get; set; }
    }
}
