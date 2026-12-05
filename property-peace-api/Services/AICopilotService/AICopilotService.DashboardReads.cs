using System.Globalization;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.RentCollection;
using brownstone_hub_api.Services.WrenActions;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string DashboardReadReceiptKind = "dashboard-read-v1";
    private static readonly Regex DashboardReadIntent = new(
        @"\bdashboard\b|\b(?:scheduled(?:\s+rent)?\b.{0,60}\b(?:cash|received|applied)|" +
        @"(?:cash|received|applied)\b.{0,60}\bscheduled(?:\s+rent)?|cash\s+received\b.{0,60}\bapplied|" +
        @"(?:applied|unapplied)\s+(?:cash|payments?))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DashboardOnlyNavigation = new(
        @"^\s*(?:show|open|view)\s+(?:me\s+)?(?:the\s+)?dashboard\s*[.!?]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DashboardLeadingMutation = new(
        @"^\s*(?:add|create|delete|edit|mark|record|remove|update)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static bool IsDashboardReadQuestion(string input) =>
        !PageOpeningRequest.IsMatch(input) && !PageLocationRequest.IsMatch(input) &&
        !DashboardOnlyNavigation.IsMatch(input) && !DashboardLeadingMutation.IsMatch(input) && DashboardReadIntent.IsMatch(input);

    /// <summary>
    /// Produces a deterministic answer from the same collection summary and allocations displayed
    /// in the landlord dashboard. It deliberately never recomputes a receipt allocation.
    /// </summary>
    internal async Task<WrenChatResponseDto?> TryBuildDashboardReadTurnAsync(long organizationId, long? propertyId,
        DateTime localToday, string input, CancellationToken cancellationToken)
    {
        if (!IsDashboardReadQuestion(input)) return null;

        var month = ReadDashboardMonth(input, localToday);
        var collection = await _rentCollectionService.GetRentCollection(organizationId, propertyId,
            includeLifetime: true, month: month);
        cancellationToken.ThrowIfCancellationRequested();
        if (collection is not { Success: true, Data.Summary: { } summary })
            return new()
            {
                Content = "I couldn’t load the dashboard rent summary right now. Try again in a moment.",
                ConversationTitle = "Dashboard rent overview"
            };

        var period = new DateTime(month!.Value.Year, month.Value.Month, 1);
        // Cash received uses the payment posting date. Scheduled-rent collection uses
        // the oldest-unpaid-first allocation, so it can include earlier posted cash.
        var postedApplied = summary.CashReceiptBreakdown.Sum(row => row.AppliedToScheduledRent);
        var postedCashNotApplied = summary.CashReceivedThisMonth - postedApplied;
        var earlierCashApplied = summary.CollectedThisMonth - postedApplied;
        var residualByType = summary.CashReceiptBreakdown
            .GroupBy(row => row.Type)
            .Select(group => new { Type = group.Key, Amount = group.Sum(row => row.Amount - row.AppliedToScheduledRent) })
            .Where(group => group.Amount != 0m)
            .OrderByDescending(group => Math.Abs(group.Amount)).ThenBy(group => group.Type, StringComparer.Ordinal)
            .Select(group => $"{Currency(group.Amount)} {group.Type.ToLowerInvariant()}")
            .ToArray();
        var response = new WrenChatResponseDto
        {
            ConversationTitle = "Dashboard rent overview",
            Content = $"{period:MMMM yyyy} dashboard rent overview: {Currency(summary.ExpectedThisMonth)} is scheduled, " +
                $"{Currency(summary.CashReceivedThisMonth)} was received, and {Currency(summary.CollectedThisMonth)} was applied to this month’s scheduled rent. " +
                $"{Currency(postedCashNotApplied)} of this month’s posted cash was not applied to this month’s scheduled rent." +
                (earlierCashApplied == 0m ? string.Empty :
                    $" {Currency(earlierCashApplied)} applied this month was posted in other months.") +
                (residualByType.Length == 0 ? string.Empty :
                    $" The posted-cash difference is {string.Join(" and ", residualByType)}."),
            Sources = [DashboardSource()],
            VoiceDisplayValues = [period.ToString("MMMM yyyy", CultureInfo.InvariantCulture)],
            Metrics =
            [
                new() { Label = "Scheduled rent", Value = summary.ExpectedThisMonth.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                new() { Label = "Cash received", Value = summary.CashReceivedThisMonth.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                new() { Label = "Applied to scheduled rent", Value = summary.CollectedThisMonth.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                new() { Label = "Posted cash not applied", Value = postedCashNotApplied.ToString("0.00", CultureInfo.InvariantCulture), Money = true },
                new() { Label = "Earlier cash applied", Value = earlierCashApplied.ToString("0.00", CultureInfo.InvariantCulture), Money = true }
            ]
        };

        var visibleSchedules = summary.ScheduledRentBreakdown
            .Where(row => row.CurrentRentRoll != 0m || row.ScheduledRent != 0m)
            .OrderByDescending(row => Math.Abs(row.ScheduledRent - row.CurrentRentRoll))
            .ThenBy(row => row.PropertyName, StringComparer.Ordinal).ThenBy(row => row.LeaseId)
            .Take(WrenDataBoundary.MaxItems / 2)
            .ToList();
        foreach (var scheduled in visibleSchedules)
        {
            var property = string.IsNullOrWhiteSpace(scheduled.UnitName)
                ? scheduled.PropertyName : $"{scheduled.PropertyName} · {scheduled.UnitName}";
            var difference = scheduled.ScheduledRent - scheduled.CurrentRentRoll;
            response.Items.Add(new()
            {
                Title = property,
                Detail = difference == 0m
                    ? "Matches the current rent roll"
                    : $"{Currency(difference)} difference between the current rent roll and this month’s scheduled rent",
                Value = $"{Currency(scheduled.CurrentRentRoll)} rent roll → {Currency(scheduled.ScheduledRent)} scheduled"
            });
        }

        foreach (var receipt in summary.CashReceiptBreakdown
                     .Where(row => row.Amount != row.AppliedToScheduledRent)
                     .OrderBy(row => row.PaymentDate).ThenBy(row => row.PaymentId)
                     .Take(Math.Max(0, WrenDataBoundary.MaxItems - response.Items.Count)))
        {
            var difference = receipt.Amount - receipt.AppliedToScheduledRent;
            response.Items.Add(new()
            {
                Title = $"{receipt.PropertyName} · {receipt.Type} · {receipt.PaymentDate:MMM d}",
                Detail = difference > 0m
                    ? $"{Currency(difference)} not applied to {period:MMMM} scheduled rent"
                    : $"{Currency(-difference)} reversed from {period:MMMM} scheduled rent",
                Value = $"{Currency(receipt.Amount)} received → {Currency(receipt.AppliedToScheduledRent)} applied"
            });
        }

        response.VoiceDisplayValues = visibleSchedules.Select(row => row.PropertyName)
            .Concat(summary.CashReceiptBreakdown.Where(row => row.Amount != row.AppliedToScheduledRent).Select(row => row.PropertyName))
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).ToArray();
        return response;
    }

    private static DateTime? ReadDashboardMonth(string input, DateTime localToday)
    {
        var year = ReadFinancialYear(input, localToday.Year);
        var month = ReadFinancialMonth(input) ?? localToday.Month;
        return new DateTime(year, month, 1);
    }

    private static WrenSourceDto DashboardSource() => new()
    {
        Kind = "dashboard",
        Label = "Dashboard",
        WorkflowRoute = "/landlord/dashboard",
        RetrievedAtUtc = DateTime.UtcNow
    };

    private static bool IsDashboardReadReceipt(string? responseJson) =>
        responseJson?.Contains($"\"_serverReceiptKind\":\"{DashboardReadReceiptKind}\"", StringComparison.Ordinal) == true;

    private async Task<bool> CanReadDashboardHistoryAsync(long organizationId, long userId,
        IEnumerable<string?> responseJson, CancellationToken cancellationToken) =>
        !responseJson.Any(IsDashboardReadReceipt) ||
        await CanReadDashboardAsync(organizationId, userId, cancellationToken);

    private async Task<bool> CanReadDashboardAsync(long organizationId, long userId, CancellationToken cancellationToken) =>
        (await AuthorizeWrenActionAsync(WrenActionTypes.ReadRentPayments, organizationId, userId, cancellationToken)).IsAvailable &&
        (await AuthorizeWrenActionAsync(WrenActionTypes.ReadFinances, organizationId, userId, cancellationToken)).IsAvailable;
}
