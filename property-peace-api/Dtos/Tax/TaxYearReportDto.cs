namespace brownstone_hub_api.Dtos.Tax
{
    public class TaxYearReportDto
    {
        public int Year { get; set; }
        public decimal TotalIncome { get; set; }
        public decimal RentIncome { get; set; }
        public decimal FeeIncome { get; set; }
        public decimal DepositIncome { get; set; }
        public decimal DepositsNeedingReview { get; set; }
        public decimal PaidExpenseTotal { get; set; }
        public decimal TotalExpenses { get; set; }
        public decimal NetIncome { get; set; }
        public string AccountingBasis { get; set; } = "cash";
        public List<TaxCategorySummaryDto> CategorySummaries { get; set; } = new();
        public List<TaxDeductibleExpenseDto> DeductibleExpenses { get; set; } = new();
        public List<TaxExpenseAdjustmentDto> ExpenseAdjustments { get; set; } = new();
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
    }

    public class TaxExpenseAdjustmentDto
    {
        public long ExpenseId { get; set; }
        public string Description { get; set; } = string.Empty;
        public string? PropertyName { get; set; }
        public decimal PaidAmount { get; set; }
        public decimal DeductibleAmount { get; set; }
        public string Reason { get; set; } = string.Empty;
    }
}

