using System.Globalization;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Services.MoneyCenter;
using brownstone_hub_api.Utils;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string FinancialReadReceiptKind = "finances-read-v1";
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
        !LeaseReference.IsMatch(input) && !RecordExpenseIntent.IsMatch(input) &&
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
            var receipts = await ReadFinalizedDepositReceiptsAsync(organizationId, propertyId, cancellationToken);
            var received = receipts.Sum(NetReceipt);
            return new()
            {
                Content = $"You have received {Currency(received)} in finalized security-deposit payments after refunds and unrecovered disputes.",
                ConversationTitle = "Security deposits received",
                Sources = [FinancialSource()],
                Metrics = [new() { Label = "Security deposits received", Value = received.ToString("0.00", CultureInfo.InvariantCulture), Money = true }]
            };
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
        var source = new EfMoneyCenterDataSource(_dataContext);
        var data = await source.LoadAsync(organizationId, new MoneyCenterQuery(
            DateTime.SpecifyKind(range.Item1, DateTimeKind.Utc), DateTime.SpecifyKind(range.Item2, DateTimeKind.Utc),
            propertyId, null), cancellationToken);

        var payments = data.Payments.Where(payment => InRange(payment.OccurredAt, range.Item1, range.Item2)).ToList();
        var incomePayments = payments.Where(payment => !payment.IsDeposit && PaymentCashBasisPolicy.IsFinalized(payment.Status)).ToList();
        var rent = incomePayments.Where(payment => !payment.FeeId.HasValue).Sum(NetReceipt);
        var fees = incomePayments.Where(payment => payment.FeeId.HasValue).Sum(NetReceipt);
        var income = rent + fees;
        var expenses = data.Expenses.Where(expense => expense.IsPaid && expense.PaidDate.HasValue &&
                InRange(expense.PaidDate.Value, range.Item1, range.Item2))
            .Sum(expense => expense.Amount);
        var label = month.HasValue
            ? new DateTime(year, month.Value, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture)
            : year.ToString(CultureInfo.InvariantCulture);
        var response = new WrenChatResponseDto
        {
            ConversationTitle = report ? "Monthly financial report" : "Financial summary",
            Sources = [FinancialSource()],
            VoiceDisplayValues = [label]
        };

        if (report)
        {
            response.Content = $"{label} financial report\n\nIncome: {Currency(income)} ({Currency(rent)} rent and {Currency(fees)} lease fees)\nPaid expenses: {Currency(expenses)}\nNet cash flow: {Currency(income - expenses)}\n\nFigures use finalized non-deposit payments and paid expenses recorded in the period.";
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
