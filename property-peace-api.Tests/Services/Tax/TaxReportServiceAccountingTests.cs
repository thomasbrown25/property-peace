using brownstone_hub_api.Dtos.Expense;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Repositories.Expenses;
using brownstone_hub_api.Repositories.Payments;
using brownstone_hub_api.Services.TaxReportService;
using brownstone_hub_api.Services.MoneyCenter;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.Tax;

public sealed class TaxReportServiceAccountingTests
{
    [Fact]
    public async Task CurrentTaxYear_MatchesFinancesThisYearRangeIncludingFutureDatedPayments()
    {
        // Use a reporting year that is always in the future so restoring a current-instant cap
        // cannot be masked by the test runner's actual date.
        var year = DateTime.UtcNow.Year + 1;
        var now = new DateTimeOffset(year, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var recordedPayment = Payment(1, 17_125m, "Completed");
        recordedPayment.PaymentDate = new DateTime(year, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var firstTestRentReceipt = Payment(2, 700m, "Completed");
        firstTestRentReceipt.PaymentDate = now.UtcDateTime;
        var secondTestRentReceipt = Payment(3, 1_355m, "Completed");
        secondTestRentReceipt.PaymentDate = now.AddDays(1).UtcDateTime;
        var nextYearPayment = Payment(4, 900m, "Completed");
        nextYearPayment.PaymentDate = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var payments = PaymentRepository([recordedPayment, firstTestRentReceipt, secondTestRentReceipt, nextYearPayment]);

        var source = PaymentSource(payments);
        var records = await ProjectPayments(payments.Object, 71);
        source.Setup(x => x.LoadAsync(71, It.IsAny<MoneyCenterQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MoneyCenterOperationalData([new(10, "Oak")], [], [], records, [], [], []));

        var report = (await Service(ExpenseRepository([]), source)
            .GetTaxYearReport(71, year)).Data!;
        var finances = await new MoneyCenterService(source.Object, new FixedTimeProvider(now)).GetOverviewAsync(71,
            new MoneyCenterQuery(new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, TimeSpan.Zero), null, null), CancellationToken.None);

        report.TotalIncome.Should().Be(19_180m,
            "the $2,055 test rent receipts are finalized inside This year's complete calendar range");
        report.TotalIncome.Should().Be(finances.CameIn,
            "Tax Center and Finances use the same cash-basis payment source and [Jan 1, Jan 1 next year) range");
    }

    [Fact]
    public async Task TaxYearReport_NetsFinalizedSettlementLossRows()
    {
        var expenses = ExpenseRepository([]);
        var payments = PaymentRepository(
        [
            Payment(1, 1_000m, "Disputed"),
            Payment(2, -150m, "Completed"),
            Payment(3, 400m, "Processing")
        ]);

        var report = (await Service(expenses, payments).GetTaxYearReport(71, 2025)).Data!;

        report.RentIncome.Should().Be(850m,
            "the original settled receipt and its durable negative loss adjustment must be netted");
        report.TotalIncome.Should().Be(850m);
        report.NetIncome.Should().Be(850m);
    }

    [Fact]
    public async Task TaxYearReport_ReconcilesPaidExpensesAndDeductions()
    {
        var paid = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var deductible = Expense(1, paid, true, paid, 1_860m);
        var nonDeductible = Expense(2, paid, true, paid, 40m);
        nonDeductible.IsTaxDeductible = false;
        var unpaid = Expense(3, paid, false, null, 500m);
        var paidNextYear = Expense(4, paid, true, new DateTime(2026, 1, 1), 900m);
        var expenses = new[] { deductible, nonDeductible, unpaid, paidNextYear };
        var source = PaymentSource(PaymentRepository([]));
        source.Setup(x => x.LoadAsync(71, It.IsAny<MoneyCenterQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MoneyCenterOperationalData([new(10, "Oak")], [], [], [], expenses.Select(e =>
                new MoneyCenterExpenseRecord(e.Id, e.PropertyId, null, e.Amount, new DateTimeOffset(paid), e.IsPaid,
                    e.PaidDate.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(e.PaidDate.Value, DateTimeKind.Utc)) : null,
                    null, "Services", e.Name, null, e.IsTaxDeductible, true)).ToList(), [], []));

        var report = (await Service(ExpenseRepository(expenses.ToList()), source).GetTaxYearReport(71, 2025)).Data!;
        var finances = await new MoneyCenterService(source.Object, new FixedTimeProvider(new DateTimeOffset(paid)))
            .GetOverviewAsync(71, new MoneyCenterQuery(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), null, null), CancellationToken.None);

        report.PaidExpenseTotal.Should().Be(1_900m).And.Be(finances.WentOut);
        report.TotalExpenses.Should().Be(1_860m);
        var adjustment = report.ExpenseAdjustments.Should().ContainSingle().Which;
        adjustment.ExpenseId.Should().Be(2);
        adjustment.PaidAmount.Should().Be(40m);
        adjustment.DeductibleAmount.Should().Be(0m);
        adjustment.Reason.Should().Be("Marked non-deductible");
    }

    [Fact]
    public async Task TaxYearReport_ExplainsLoanAndCapitalExpenseAdjustments()
    {
        var paid = new DateTime(2025, 6, 1);
        var loan = Expense(1, paid, true, paid, 600m);
        loan.IsLoanPayment = true;
        loan.LoanInterestAmount = 560m;
        var improvement = Expense(2, paid, true, paid, 900m);
        improvement.TaxCategory = ETaxCategory.Improvements;

        var report = (await Service(ExpenseRepository([loan, improvement]), PaymentRepository([]))
            .GetTaxYearReport(71, 2025)).Data!;

        report.PaidExpenseTotal.Should().Be(1_500m);
        report.TotalExpenses.Should().Be(560m);
        report.ExpenseAdjustments.Should().Contain(e => e.ExpenseId == 1 && e.DeductibleAmount == 560m);
        report.ExpenseAdjustments.Should().Contain(e => e.ExpenseId == 2 && e.DeductibleAmount == 0m);
    }

    [Fact]
    public async Task ExpenseReports_UsePaidDateAndExcludeUnpaidOrMalformedExpensesConsistently()
    {
        var included = Expense(1, new DateTime(2024, 12, 20), true, new DateTime(2025, 1, 5), 700m);
        var unpaid = Expense(2, new DateTime(2025, 2, 1), false, null, 800m);
        var malformed = Expense(3, new DateTime(2025, 3, 1), true, null, 900m);
        var paidNextYear = Expense(4, new DateTime(2025, 4, 1), true, new DateTime(2026, 1, 2), 1_000m);
        var expenses = ExpenseRepository([included, unpaid, malformed, paidNextYear]);
        var payments = PaymentRepository([]);
        var service = Service(expenses, payments);

        var report = (await service.GetTaxYearReport(71, 2025)).Data!;
        var categories = (await service.GetTaxCategorySummary(71, 2025)).Data!;
        var deductible = (await service.GetTaxDeductibleExpenses(71, 2025)).Data!;
        var forms1099 = (await service.GetForm1099Data(71, 2025)).Data!;
        var readiness = (await service.GetTaxReadiness(71, 2025)).Data!;
        var export = (await service.ExportToAccountingSoftware(71, "csv", 2025)).Data!;

        report.AccountingBasis.Should().Be("cash");
        report.TotalExpenses.Should().Be(700m);
        report.DeductibleExpenses.Should().ContainSingle().Which.ExpenseDate.Should().Be(new DateTime(2025, 1, 5));
        categories.Should().ContainSingle().Which.TotalAmount.Should().Be(700m);
        deductible.Should().ContainSingle().Which.ExpenseId.Should().Be(1);
        forms1099.Should().ContainSingle().Which.TotalAmount.Should().Be(700m);
        readiness.TotalExpenseCount.Should().Be(1);
        readiness.DeductibleExpenseCount.Should().Be(1);
        export.FileContent.Should().Contain("2025-01-05");
        export.FileContent.Should().NotContain("2024-12-20").And.NotContain("Expense 2").And.NotContain("Expense 3").And.NotContain("Expense 4");

        expenses.Verify(x => x.GetExpensesForTaxReporting(71),
            Times.AtLeastOnce, "cash-basis filtering must not pre-filter invoices by ExpenseDate");
    }

    [Fact]
    public async Task DocumentedEscrowAndFullRefund_AreVisibleWithoutBlockingReadiness()
    {
        var received = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var rent = new MoneyCenterPaymentRecord(4, 10, null, 20, 1_500m, new DateTimeOffset(received),
            "Completed", false, "Rent", null, null, 0, 0, false);
        var service = Service(ExpenseRepository([]), CashPaymentSource([
            DepositReceipt(1, 81, 400m, received, new(400m, true, received, null, null)),
            DepositReceipt(2, 82, 500m, received, new(500m, false, received, received.AddDays(30), 500m)),
            DepositReceipt(3, 83, 300m, received, status: "Processing"), rent
        ]));

        var readiness = (await service.GetTaxReadiness(71, 2025)).Data!;
        var report = (await service.GetTaxYearReport(71, 2025)).Data!;

        readiness.DepositActivity.Select(payment => payment.DepositId).Should().BeEquivalentTo(new long?[] { 81, 82 });
        readiness.DepositActivity.Should().OnlyContain(payment => payment.LeaseId == 20);
        readiness.DepositActivity.Select(payment => payment.Status).Should().BeEquivalentTo(new[] { "Held in escrow", "Full refund recorded" });
        var depositItem = readiness.Items.Should().ContainSingle(item => item.Key == "deposits").Which;
        depositItem.Status.Should().Be("ready");
        depositItem.Count.Should().Be(0);
        readiness.DepositReviewCount.Should().Be(0);
        readiness.IsReadyForAccountant.Should().BeTrue();
        readiness.OverallScore.Should().Be(100);
        report.TotalIncome.Should().Be(1_500m);
        report.DepositIncome.Should().Be(0);
    }

    [Fact]
    public async Task MissingAndPartialDepositDispositions_RemainReviewableOncePerDeposit()
    {
        var received = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var partialRefund = new MoneyCenterDepositState(500m, true, received, received.AddDays(30), 100m);
        var nextYearRefund = new MoneyCenterDepositState(600m, false, received, new DateTime(2026, 1, 1), 600m);
        var service = Service(ExpenseRepository([]), CashPaymentSource([
            DepositReceipt(1, 81, 400m, received),
            DepositReceipt(2, 81, 50m, received.AddDays(1)),
            DepositReceipt(3, 82, 500m, received, partialRefund),
            DepositReceipt(4, 83, 600m, received, nextYearRefund)
        ]));

        var readiness = (await service.GetTaxReadiness(71, 2025)).Data!;
        var report = (await service.GetTaxYearReport(71, 2025)).Data!;

        readiness.DepositReviewCount.Should().Be(3);
        readiness.DepositReviewQueue.Select(payment => payment.DepositId).Should().BeEquivalentTo(new long?[] { 81, 82, 83 });
        readiness.DepositActivity.Should().HaveCount(4).And.OnlyContain(payment => payment.NeedsReview);
        readiness.DepositActivity.Single(payment => payment.DepositId == 82).Status.Should().Be("Partial refund recorded");
        readiness.DepositActivity.Single(payment => payment.DepositId == 83).Status.Should().Be("Disposition not recorded");
        readiness.IsReadyForAccountant.Should().BeFalse();
        report.DepositsNeedingReview.Should().Be(1_550m);
    }

    [Fact]
    public async Task YearFilters_IncludeSubSecondFinalInstant_AndExcludeNextYearAcrossReportsAndExports()
    {
        var finalInstant = new DateTime(2025, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9_999_999);
        var nextYear = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var inYearExpense = Expense(1, finalInstant, true, finalInstant, 700m);
        var nextYearExpense = Expense(2, nextYear, true, nextYear, 900m);
        var inYearPayment = Payment(1, 100m, "Completed");
        inYearPayment.PaymentDate = finalInstant;
        var nextYearPayment = Payment(2, 200m, "Completed");
        nextYearPayment.PaymentDate = nextYear;
        var service = Service(ExpenseRepository([inYearExpense, nextYearExpense]),
            PaymentRepository([inYearPayment, nextYearPayment]));

        var report = (await service.GetTaxYearReport(71, 2025)).Data!;
        var deductible = (await service.GetTaxDeductibleExpenses(71, 2025)).Data!;
        var export = (await service.ExportToAccountingSoftware(71, "csv", 2025)).Data!;

        report.RentIncome.Should().Be(100m);
        report.TotalExpenses.Should().Be(700m);
        report.EndDate.Should().Be(nextYear, "the year range has an exclusive upper bound");
        deductible.Select(x => x.ExpenseId).Should().Equal(1);
        export.FileContent.Should().Contain("100.00").And.Contain("Expense 1");
        export.FileContent.Should().NotContain("200.00").And.NotContain("Expense 2");
    }

    private static LoadExpenseDto Expense(long id, DateTime expenseDate, bool isPaid, DateTime? paidDate, decimal amount) => new()
    {
        Id = id,
        PropertyId = 10,
        PropertyName = "Oak",
        Name = $"Expense {id}",
        Amount = amount,
        ExpenseDate = expenseDate,
        IsPaid = isPaid,
        PaidDate = paidDate,
        IsTaxDeductible = true,
        TaxCategory = ETaxCategory.Services,
        VendorName = "Vendor",
        VendorRequires1099 = true,
        ReceiptUrl = "receipt.pdf"
    };

    private static LoadPaymentDto Payment(long id, decimal amount, string status) => new()
    {
        Id = id,
        LeaseId = 20,
        PropertyId = 10,
        PaymentDate = new DateTime(2025, 6, 1),
        Amount = amount,
        Status = status
    };

    private static MoneyCenterPaymentRecord DepositReceipt(long id, long depositId, decimal amount, DateTime received,
        MoneyCenterDepositState? state = null, string status = "Completed") => new(id, 10, null, 20, amount,
            new DateTimeOffset(received), status, true, "Deposit", null, null, 0, 0, false,
            DepositId: depositId, DepositState: state);

    private static Mock<IMoneyCenterDataSource> CashPaymentSource(List<MoneyCenterPaymentRecord> rows)
    {
        var source = new Mock<IMoneyCenterDataSource>();
        source.Setup(x => x.LoadPaymentsAsync(71, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(rows);
        return source;
    }

    private static Mock<IExpenseRepository> ExpenseRepository(List<LoadExpenseDto> rows)
    {
        var repository = new Mock<IExpenseRepository>();
        repository.Setup(x => x.GetExpensesForTaxReporting(71))
            .ReturnsAsync(rows);
        return repository;
    }

    private static Mock<IPaymentRepository> PaymentRepository(List<LoadPaymentDto> rows)
    {
        var repository = new Mock<IPaymentRepository>();
        repository.Setup(x => x.GetLifetimePaymentsByOrganizationId(71)).ReturnsAsync(rows);
        return repository;
    }

    private static TaxReportService Service(Mock<IExpenseRepository> expenses, Mock<IPaymentRepository> payments) =>
        Service(expenses, PaymentSource(payments));

    private static TaxReportService Service(Mock<IExpenseRepository> expenses, Mock<IMoneyCenterDataSource> payments) =>
        new(expenses.Object, NullLogger<TaxReportService>.Instance, payments.Object);

    private static Mock<IMoneyCenterDataSource> PaymentSource(Mock<IPaymentRepository> payments)
    {
        var source = new Mock<IMoneyCenterDataSource>();
        source.Setup(x => x.LoadPaymentsAsync(It.IsAny<long>(), null, null, It.IsAny<CancellationToken>()))
            .Returns((long organizationId, long? _, long? _, CancellationToken _) => ProjectPayments(payments.Object, organizationId));
        return source;
    }

    private static async Task<IReadOnlyList<MoneyCenterPaymentRecord>> ProjectPayments(IPaymentRepository payments, long organizationId) =>
        (await payments.GetLifetimePaymentsByOrganizationId(organizationId)).Select(payment => new MoneyCenterPaymentRecord(
            payment.Id, payment.PropertyId, payment.UnitId, payment.LeaseId, payment.Amount,
            new DateTimeOffset(payment.PaymentDate), payment.Status, payment.DepositId.HasValue,
            payment.FeeId.HasValue ? "Lease fee" : payment.DepositId.HasValue ? "Deposit" : "Rent",
            payment.Method, payment.Reference, 0m, 0m, false, payment.FeeId, payment.DepositId,
            payment.TenantName, payment.PropertyName, payment.UnitName, payment.FeeName)).ToList();

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
