using System.Globalization;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Services.MoneyCenter;
using brownstone_hub_api.Utils;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string FinancialReadReceiptKind = "finances-read-v1";
    private sealed record DepositChargeSummary(decimal SecurityStated, decimal Stated, decimal Paid, decimal Remaining,
        decimal ClassifiedReceipts);
    private sealed record DepositLeaseChargeSummary(long LeaseId, decimal Stated, decimal Paid, decimal Remaining);
    private sealed record DepositChargeDetails(DepositChargeSummary Summary, IReadOnlyList<DepositLeaseChargeSummary> Leases);
    private static readonly Regex FinancialReadIntent = new(
        @"\b(?:income|expenses?|spending|profit|loss|net\s+(?:income|profit)|security\s+deposits?|deposits?|financial(?:s|\s+(?:summary|report))?|monthly\s+report)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex MonthlyReportIntent = new(
        @"\b(?:draft|write|create|make|show|give)\b.{0,60}\b(?:monthly|month(?:ly)?)\s+report\b|\bmonthly\s+report\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex YearIntent = new(@"\b(?<year>20\d{2})\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex MonthIntent = new(
        @"\b(?:in|for|during)\s+(?<month>january|february|march|april|may|june|july|august|september|october|november|december)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static bool IsFinancialReadQuestion(string input) => FinancialReadIntent.IsMatch(input) &&
        (!LeaseReference.IsMatch(input) || (ContainsDepositQuestion(input) && HasDepositBreakdownRequest(input))) &&
        !RecordExpenseIntent.IsMatch(input) &&
        (!WriteCapabilityRequest.IsMatch(input) || MonthlyReportIntent.IsMatch(input)) &&
        !Regex.IsMatch(input, @"\b(?:how\s+(?:do|should|can)\s+(?:i|we)|deductible|tax(?:es|able|ation)?|escrow\s+rules|legal|accounting\s+rules)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Produces deterministic, cash-basis Wren answers from the same Money Center records that power Finances.
    /// The caller persists the returned response before reaching model planning or unavailable-capability handling.
    /// </summary>
    internal async Task<WrenChatResponseDto?> TryBuildFinancialReadTurnAsync(long organizationId, long? propertyId,
        DateTime localToday, string input, CancellationToken cancellationToken)
    {
        if (!IsFinancialReadQuestion(input)) return null;

        var report = MonthlyReportIntent.IsMatch(input);
        if (!report && ContainsDepositQuestion(input))
        {
            var depositDetails = await ReadDepositChargeDetailsAsync(organizationId, propertyId, null, localToday, cancellationToken);
            var deposits = depositDetails.Summary;
            var breakdownRequested = HasDepositBreakdownRequest(input);
            var depositResponse = new WrenChatResponseDto
            {
                Content = $"Your current long-term leases have stated deposit charges of {Currency(deposits.Stated)} ({Currency(deposits.SecurityStated)} security deposits): {Currency(deposits.Paid)} is paid against those charges and {Currency(deposits.Remaining)} remains. " +
                    $"Finalized payments classified as deposits total {Currency(deposits.ClassifiedReceipts)}. Stated charges include security, pet, and other lease deposits.",
                ConversationTitle = "Lease deposit balances",
                Sources = [FinancialSource()],
                Metrics =
                [
                    new() { Label = "Stated security deposits", Value = deposits.SecurityStated.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                    new() { Label = "Stated deposit charges", Value = deposits.Stated.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                    new() { Label = "Paid against deposit charges", Value = deposits.Paid.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                    new() { Label = "Remaining deposit charges", Value = deposits.Remaining.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                    new() { Label = "Finalized deposit-type payments", Value = deposits.ClassifiedReceipts.ToString("0.00", CultureInfo.InvariantCulture), Money = true }
                ]
            };
            if (breakdownRequested)
            {
                var breakdown = depositDetails.Leases.OrderBy(lease => lease.LeaseId).ToArray();
                depositResponse.Content += breakdown.Length == 0
                    ? " There are no current long-term lease deposit charges to break down."
                    : " Breakdown by lease: " + string.Join("; ", breakdown.Select(lease =>
                        $"Lease {lease.LeaseId}: {Currency(lease.Stated)} stated, {Currency(lease.Paid)} paid, {Currency(lease.Remaining)} remaining")) + ".";
                depositResponse.Items = breakdown.Select(lease => new WrenResultItemDto
                {
                    Title = $"Lease {lease.LeaseId}",
                    Detail = $"Stated {Currency(lease.Stated)}; paid {Currency(lease.Paid)}",
                    Value = Currency(lease.Remaining)
                }).ToList();
            }
            return depositResponse;
        }

        var previousMonth = Regex.IsMatch(input, @"\b(?:last|previous)\s+month\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var currentMonth = Regex.IsMatch(input, @"\b(?:this|current)\s+month\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var defaultPeriod = previousMonth ? localToday.AddMonths(-1) : localToday;
        var year = ReadFinancialYear(input, defaultPeriod.Year);
        var month = ReadFinancialMonth(input);
        if (report || previousMonth || currentMonth) month ??= defaultPeriod.Month;
        var range = month.HasValue
            ? (new DateTime(year, month.Value, 1), new DateTime(year, month.Value, 1).AddMonths(1))
            : (new DateTime(year, 1, 1), new DateTime(year + 1, 1, 1));
        var annualRange = (new DateTime(year, 1, 1), new DateTime(year + 1, 1, 1));
        var annualAndMonthlyCollections = !report && month.HasValue && YearIntent.IsMatch(input) && ContainsIncomeQuestion(input) &&
            ContainsExpenseQuestion(input) && ContainsCollectionQuestion(input);
        var loadRange = annualAndMonthlyCollections ? annualRange : range;
        var source = new EfMoneyCenterDataSource(_dataContext);
        var data = await source.LoadAsync(organizationId, new MoneyCenterQuery(
            DateTime.SpecifyKind(loadRange.Item1, DateTimeKind.Utc), DateTime.SpecifyKind(loadRange.Item2, DateTimeKind.Utc),
            propertyId, null), cancellationToken);

        var totals = ReadFinancialTotals(data, range.Item1, range.Item2);
        var income = totals.Income;
        var expenses = totals.Expenses;
        var label = month.HasValue
            ? new DateTime(year, month.Value, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture)
            : year.ToString(CultureInfo.InvariantCulture);
        var response = new WrenChatResponseDto
        {
            ConversationTitle = report ? "Monthly financial report" : "Financial summary",
            Sources = [FinancialSource()],
            VoiceDisplayValues = [label]
        };

        if (annualAndMonthlyCollections)
        {
            var annualTotals = ReadFinancialTotals(data, annualRange.Item1, annualRange.Item2);
            var monthPayments = data.Payments.Where(payment => InRange(payment.OccurredAt, range.Item1, range.Item2) &&
                    PaymentCashBasisPolicy.IsFinalized(payment.Status))
                .ToList();
            // Finances' posted cash card uses finalized payment amounts. Keep that gross collection
            // fact distinct from cash-basis income, which correctly excludes deposits and refunds.
            var postedCollections = monthPayments.Sum(payment => payment.Amount);
            var monthlyNonDepositIncome = totals.Income;
            var depositCollections = monthPayments.Where(payment => payment.IsDeposit).Sum(payment => payment.Amount);
            var monthLabel = new DateTime(year, month.Value, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            response.ConversationTitle = "Financial summary";
            response.Content = $"For {year}, cash-basis income is {Currency(annualTotals.Income)}, paid expenses are {Currency(annualTotals.Expenses)}, and net cash flow is {Currency(annualTotals.Income - annualTotals.Expenses)}. " +
                $"In {monthLabel}, {Currency(postedCollections)} in finalized payments was collected, including {Currency(depositCollections)} in deposit payments. Cash-basis non-deposit income for the month is {Currency(monthlyNonDepositIncome)}. Income excludes security deposits; collections include them.";
            response.Metrics = FinancialMetrics(annualTotals.Income, annualTotals.Expenses);
            response.Metrics.Add(new() { Label = $"{monthLabel} posted collections", Value = postedCollections.ToString("0.00", CultureInfo.InvariantCulture), Money = true });
            response.Metrics.Add(new() { Label = $"{monthLabel} non-deposit income", Value = monthlyNonDepositIncome.ToString("0.00", CultureInfo.InvariantCulture), Money = true });
            return response;
        }

        if (report)
        {
            response.Content = $"{label} financial report\n\nIncome: {Currency(income)} ({Currency(totals.Rent)} rent and {Currency(totals.Fees)} lease fees)\nPaid expenses: {Currency(expenses)}\nNet cash flow: {Currency(income - expenses)}\n\nFigures use finalized non-deposit payments and paid expenses recorded in the period.";
            response.Metrics = FinancialMetrics(income, expenses);
            return response;
        }

        if (ContainsExpenseQuestion(input) && !ContainsIncomeQuestion(input))
        {
            response.Content = $"Your paid expenses for {label} are {Currency(expenses)}.";
            response.Metrics = [new() { Label = "Paid expenses", Value = expenses.ToString("0.00", CultureInfo.InvariantCulture), Money = true }];
            return response;
        }

        if (ContainsIncomeQuestion(input) && !ContainsExpenseQuestion(input))
        {
            response.Content = $"Your cash-basis income for {label} is {Currency(income)}. It includes finalized rent and lease-fee payments and excludes security deposits.";
            response.Metrics = [new() { Label = "Income", Value = income.ToString("0.00", CultureInfo.InvariantCulture), Money = true }];
            return response;
        }

        response.Content = $"Financial summary for {label}: income {Currency(income)}, paid expenses {Currency(expenses)}, and net cash flow {Currency(income - expenses)}. Security deposits are excluded from income.";
        response.Metrics = FinancialMetrics(income, expenses);
        return response;
    }

    private static bool InRange(DateTimeOffset value, DateTime from, DateTime to) =>
        value >= new DateTimeOffset(from, TimeSpan.Zero) && value < new DateTimeOffset(to, TimeSpan.Zero);

    private static decimal NetReceipt(MoneyCenterPaymentRecord payment) =>
        PaymentCashBasisPolicy.NetReceiptAmount(payment.Amount, payment.RefundedAmount, payment.UnrecoveredDisputeAmount);

    // Deposit entities may express a lease obligation. A Payment linked to a deposit is the receipt;
    // use the same Money Center projection as Finances so Wren cannot count an unpaid stated amount.
    private async Task<IReadOnlyList<MoneyCenterPaymentRecord>> ReadFinalizedDepositReceiptsAsync(long organizationId,
        long? propertyId, CancellationToken cancellationToken)
    {
        var payments = await new EfMoneyCenterDataSource(_dataContext)
            .LoadPaymentsAsync(organizationId, propertyId, null, cancellationToken);
        return payments.Where(payment => payment.IsDeposit && PaymentCashBasisPolicy.IsFinalized(payment.Status))
            .ToList();
    }

    // This is the deposit-only portion of the Finances lease-charge ledger, batched for portfolio
    // reads. It deliberately credits only Deposit records and finalized DepositId payments; ordinary
    // rent payments must never be inferred to be deposits from a lease's remaining balance.
    private async Task<DepositChargeSummary> ReadDepositChargeSummaryAsync(long organizationId, long? propertyId,
        long? leaseId, DateTime? currentLeaseDate, CancellationToken cancellationToken)
        => (await ReadDepositChargeDetailsAsync(organizationId, propertyId, leaseId, currentLeaseDate, cancellationToken)).Summary;

    private async Task<DepositChargeDetails> ReadDepositChargeDetailsAsync(long organizationId, long? propertyId,
        long? leaseId, DateTime? currentLeaseDate, CancellationToken cancellationToken)
    {
        var leaseQuery = _dataContext.Leases.AsNoTracking()
            .Where(lease => (lease.OrganizationId == organizationId || lease.OrganizationId == null) &&
                !lease.IsDeleted && !lease.Unit.Property.IsDeleted &&
                lease.Unit.Property.OrganizationId == organizationId && lease.Unit.Property.Organization != null &&
                lease.Unit.Property.Organization.IsActive && !lease.Unit.Property.Organization.IsDeleted &&
                (!propertyId.HasValue || lease.Unit.PropertyId == propertyId.Value) &&
                (!leaseId.HasValue || lease.Id == leaseId.Value));
        // Portfolio deposit totals must use the same current long-term lease scope as Wren's
        // portfolio and rent-roll reads. An explicit lease lookup intentionally remains historical.
        if (!leaseId.HasValue && currentLeaseDate.HasValue)
            leaseQuery = leaseQuery.Where(LeaseOccupancy.ActiveOn(currentLeaseDate.Value))
                .Where(lease => lease.Unit.RentalMode == ERentalMode.LongTerm);
        var leases = await leaseQuery
            .Select(lease => new { lease.Id, Security = lease.DepositAmount ?? 0m, Pet = lease.PetDepositAmount ?? 0m })
            .ToListAsync(cancellationToken);
        if (leases.Count == 0) return new(new(0m, 0m, 0m, 0m, 0m), []);
        var leaseIds = leases.Select(lease => lease.Id).ToHashSet();
        var otherDepositRows = await _dataContext.LeaseDeposits.AsNoTracking()
            .Where(deposit => deposit.OrganizationId == organizationId && leaseIds.Contains(deposit.LeaseId))
            .Select(deposit => new { deposit.LeaseId, deposit.Amount })
            .ToListAsync(cancellationToken);
        var otherDeposits = otherDepositRows.GroupBy(deposit => deposit.LeaseId)
            .ToDictionary(group => group.Key, group => group.Sum(deposit => Math.Max(0m, deposit.Amount)));
        var depositReceipts = await _dataContext.Deposits.AsNoTracking()
            .Where(deposit => deposit.OrganizationId == organizationId && leaseIds.Contains(deposit.LeaseId))
            .Select(deposit => new { deposit.Id, deposit.LeaseId, deposit.Amount, deposit.ReceivedDate })
            .ToListAsync(cancellationToken);
        var receiptIds = depositReceipts.Select(deposit => deposit.Id).ToHashSet();
        var unrecordedPaymentCredits = await _dataContext.Payments.AsNoTracking()
            .Where(payment => payment.OrganizationId == organizationId && leaseIds.Contains(payment.LeaseId) &&
                payment.DepositId.HasValue && !receiptIds.Contains(payment.DepositId.Value) && payment.Amount > 0m &&
                payment.Status != null && (payment.Status.ToLower() == "completed" || payment.Status.ToLower() == "paid"))
            .GroupBy(payment => payment.LeaseId)
            .Select(group => new { LeaseId = group.Key, Amount = group.Sum(payment => payment.Amount) })
            .ToDictionaryAsync(group => group.LeaseId, group => group.Amount, cancellationToken);
        var recordedCredits = depositReceipts.Where(deposit => deposit.Amount > 0m && deposit.ReceivedDate != default)
            .GroupBy(deposit => deposit.LeaseId)
            .ToDictionary(group => group.Key, group => group.Sum(deposit => deposit.Amount));
        var details = leases.Select(lease =>
        {
            var stated = Math.Max(0m, lease.Security) + Math.Max(0m, lease.Pet) + otherDeposits.GetValueOrDefault(lease.Id);
            var paid = Math.Min(stated, recordedCredits.GetValueOrDefault(lease.Id) + unrecordedPaymentCredits.GetValueOrDefault(lease.Id));
            return new DepositLeaseChargeSummary(lease.Id, stated, paid, stated - paid);
        }).ToArray();
        var receipts = await ReadFinalizedDepositReceiptsAsync(organizationId, propertyId, cancellationToken);
        if (leaseId.HasValue) receipts = receipts.Where(payment => payment.LeaseId == leaseId.Value).ToList();
        return new(new(
            leases.Sum(lease => Math.Max(0m, lease.Security)),
            details.Sum(lease => lease.Stated),
            details.Sum(lease => lease.Paid),
            details.Sum(lease => lease.Remaining),
            receipts.Sum(NetReceipt)), details);
    }

    private static string Currency(decimal value) => value.ToString("C2", CultureInfo.GetCultureInfo("en-US"));

    private static int ReadFinancialYear(string input, int fallback) =>
        YearIntent.Match(input) is { Success: true } match && int.TryParse(match.Groups["year"].Value, out var year) ? year :
            Regex.IsMatch(input, @"\b(?:last|previous)\s+year\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? fallback - 1 : fallback;

    private static int? ReadFinancialMonth(string input)
    {
        var value = MonthIntent.Match(input).Groups["month"].Value;
        return DateTime.TryParseExact(value, "MMMM", CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date.Month : null;
    }

    private static bool ContainsIncomeQuestion(string input) => Regex.IsMatch(input, @"\b(?:income|revenue|rent\s+(?:collected|income)|fees?)\b", RegexOptions.IgnoreCase);
    private static bool ContainsExpenseQuestion(string input) => Regex.IsMatch(input, @"\b(?:expenses?|spending|costs?)\b", RegexOptions.IgnoreCase);
    private static bool ContainsDepositQuestion(string input) => Regex.IsMatch(input, @"\b(?:security\s+)?deposits?\b", RegexOptions.IgnoreCase);
    private static bool ContainsCollectionQuestion(string input) => Regex.IsMatch(input, @"\b(?:collect(?:ed|ing|ions?)?|posted\s+(?:payments?|cash))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static bool HasDepositBreakdownRequest(string input) => Regex.IsMatch(input,
        @"\b(?:breakdown|by\s+lease|each\s+lease|per\s+lease|lease\s+by\s+lease|all\s+leases)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static FinancialTotals ReadFinancialTotals(MoneyCenterOperationalData data, DateTime from, DateTime to)
    {
        var payments = data.Payments.Where(payment => InRange(payment.OccurredAt, from, to)).ToList();
        var incomePayments = payments.Where(payment => !payment.IsDeposit && PaymentCashBasisPolicy.IsFinalized(payment.Status)).ToList();
        var rent = incomePayments.Where(payment => !payment.FeeId.HasValue).Sum(NetReceipt);
        var fees = incomePayments.Where(payment => payment.FeeId.HasValue).Sum(NetReceipt);
        var expenses = data.Expenses.Where(expense => expense.IsPaid && expense.PaidDate.HasValue &&
                InRange(expense.PaidDate.Value, from, to))
            .Sum(expense => expense.Amount);
        return new(rent + fees, expenses, rent, fees);
    }

    private sealed record FinancialTotals(decimal Income, decimal Expenses, decimal Rent, decimal Fees);

    private static List<WrenMetricDto> FinancialMetrics(decimal income, decimal expenses) =>
    [
        new() { Label = "Income", Value = income.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
        new() { Label = "Paid expenses", Value = expenses.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
        new() { Label = "Net cash flow", Value = (income - expenses).ToString("0.00", CultureInfo.InvariantCulture), Money = true }
    ];

    private static WrenSourceDto FinancialSource() => new()
    {
        Kind = "finances", Label = "Finances", WorkflowRoute = "/landlord/finances", RetrievedAtUtc = DateTime.UtcNow
    };
}
