using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.RentCollection;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;
using brownstone_hub_api.Utils;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string PortfolioPropertyListReceiptKey = "_portfolioPropertyIds";
    private const RegexOptions ReadPhraseOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex OverviewQuestion = new(
        @"\b(?:portfolio\s+(?:summary|overview|snapshot|status|health)|(?:summary|overview|snapshot|status|health)\s+(?:of|for|on)\s+(?:(?:my|our|the)\s+)?portfolio|summari[sz]e\s+(?:(?:my|our|the)\s+)?portfolio|how(?:['’]s|\s+is)\s+(?:(?:my|our|the)\s+)?portfolio\s+doing)\b", ReadPhraseOptions);
    private static readonly Regex RiskQuestion = new(
        @"\b(?:(?:anything|what)\s+(?:(?:should|do|must)\s+(?:i|we)\s+|(?:i|we)\s+(?:should|must)\s+)?(?:worry\s+about|be\s+worried\s+about|need\s+to\s+address|needs?\s+(?:(?:my|our)\s+)?attention)|what(?:['’]s|\s+is)\s+going\s+on\s+with\s+(?:(?:my|our|the)\s+)?(?:properties|portfolio)|portfolio\s+risks?)\b", ReadPhraseOptions);
    private static readonly Regex RentRollQuestion = new(@"\b(?:rent\s+roll|average\s+(?:monthly\s+)?rent|monthly\s+rent\s+total|total\s+monthly\s+rent)\b", ReadPhraseOptions);
    private static readonly Regex OverdueRatioQuestion = new(@"\b(?:percent(?:age)?|share|ratio)\b|%", ReadPhraseOptions);
    private static readonly Regex ExpirationQuestion = new(@"\b(?:leases?\b.{0,35}\b(?:expir(?:e|es|ing|ation|ations)|ending|coming\s+up\s+for\s+renewal)|(?:upcoming|next)\s+(?:lease\s+)?(?:expirations?|renewals?))\b", ReadPhraseOptions);
    private static readonly Regex ExpirationWindow = new(@"\b(?:next|within|in)\s+(?:the\s+next\s+)?(?<days>\d{1,3})\s+days?\b", ReadPhraseOptions);
    private static readonly Regex OpenMaintenanceRead = new(@"\b(?:open|unresolved|outstanding|active)\s+(?:(?:my|our|the)\s+)?(?:maintenance|repairs?)(?:\s+(?:requests?|tickets?))?\b", ReadPhraseOptions);
    private static readonly Regex UrgentMaintenanceRead = new(@"\b(?:(?:urgent|high[- ]priority|emergency)\s+(?:open\s+)?(?:maintenance|repair(?:s|\s+requests?))|(?:maintenance|repairs?)\s+(?:that\s+(?:are|is)\s+)?(?:urgent|high[- ]priority))\b", ReadPhraseOptions);
    private static readonly Regex MaintenanceDetailWords = new(@"\b(?:details?|timelines?|estimates?|access\s+instructions?|attachments?)\b", ReadPhraseOptions);
    private static readonly Regex HighPriorityMaintenanceRead = new(
        @"\b(?:high[-\s]priority\s+(?:open\s+)?(?:maintenance|repairs?|tickets?)|(?:maintenance(?:\s+requests?)?|repairs?|tickets?)\s+(?:(?:that\s+)?(?:is|are)\s+)?high[-\s]priority)\b", ReadPhraseOptions);
    private static readonly Regex OrdinalPropertyRead = new(@"^\s*(?:(?:and|so)\s+)?(?:(?:what|how)\s+about|tell\s+me\s+about|show\s+me|open)\s+(?:the\s+)?(?<ordinal>first|second|third|fourth|fifth|sixth|seventh|eighth|[1-8](?:st|nd|rd|th))\s+(?:one|property)\s*[?.!]*$", ReadPhraseOptions);
    private static readonly Regex FocusedMonthlyRentRead = new(@"^\s*(?:(?:and|so)\s+)?(?:how\s+much\s+(?:is\s+(?:that|it|the\s+rent)|does\s+it\s+rent\s+for)\s+(?:per|a|each)\s+month|what(?:['’]s|\s+is)\s+(?:(?:its|the)\s+)?monthly\s+rent)\s*[?.!]*$", ReadPhraseOptions);
    private static readonly Regex ChecklistScheduleRead = new(@"\b(?:(?:upcoming|scheduled)\s+(?:[\w-]+\s+){0,3}checklists?|checklists?\b.{0,40}\b(?:coming\s+up|upcoming|scheduled))\b", ReadPhraseOptions);
    private static readonly Regex ChecklistNamedScope = new(@"\b(?:for|at)\s+(?!this|that|the\s+current).+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private enum PortfolioRead { Overview, Risks, RentRoll, AverageRent, OverdueRatio, Expirations, OpenMaintenance, HighPriorityMaintenance, UrgentMaintenance }
    private sealed record PortfolioProperty(long Id, string Name, string? Address, int UnitCount, bool HasLongTermUnits)
    {
        public string Label => SafeMaintenanceLabel(Name, true) ?? SafeMaintenanceLabel(Address, true) ?? "Unnamed property";
    }

    private sealed record PortfolioLease(long Id, long UnitId, long PropertyId, decimal? Rent, string? Frequency, DateTime? EndDate);
    private sealed record PortfolioMaintenance(long Id, string Property, string? Address, string Title,
        EMaintenanceStatus Status, EMaintenancePriority Priority)
    {
        public string PropertyLabel => SafeMaintenanceLabel(Property, true) ?? SafeMaintenanceLabel(Address, true) ?? "Unnamed property";
        public string RequestLabel => SafeMaintenanceLabel(Title) ?? "Maintenance request";
    }

    private sealed record PortfolioReadResponse(WrenChatResponseDto Response, List<string?> DisplayValues,
        MaintenanceAccess? Access = null, long[]? PropertyIds = null);

    private static PortfolioRead? MatchPortfolioRead(string input)
    {
        if (WriteCapabilityRequest.IsMatch(input)) return null;
        if (RiskQuestion.IsMatch(input)) return PortfolioRead.Risks;
        if (OverviewQuestion.IsMatch(input)) return PortfolioRead.Overview;
        if (RentRollQuestion.IsMatch(input))
        {
            if (OverdueRatioQuestion.IsMatch(input) && IsOverdueRentStatusRequest(input)) return PortfolioRead.OverdueRatio;
            return input.Contains("average", StringComparison.OrdinalIgnoreCase) ? PortfolioRead.AverageRent : PortfolioRead.RentRoll;
        }
        if (ExpirationQuestion.IsMatch(input) && !LeaseReference.IsMatch(input)) return PortfolioRead.Expirations;
        if (HighPriorityMaintenanceRead.IsMatch(input)) return PortfolioRead.HighPriorityMaintenance;
        if (UrgentMaintenanceRead.IsMatch(input) && !MaintenanceDetailWords.IsMatch(input)) return PortfolioRead.UrgentMaintenance;
        if (OpenMaintenanceRead.IsMatch(input) && !UrgentMaintenanceRead.IsMatch(input)) return PortfolioRead.OpenMaintenance;
        return null;
    }

    private async Task<PortfolioReadResponse> ReadPortfolioFactsAsync(WrenConversation conversation, long? propertyId,
        PortfolioRead kind, string input, string? clientTimeZone, CancellationToken cancellationToken)
    {
        var organizationId = conversation.OrganizationId;
        var userId = conversation.UserId;
        if (kind is PortfolioRead.OpenMaintenance or PortfolioRead.HighPriorityMaintenance or PortfolioRead.UrgentMaintenance)
            return await ReadOpenMaintenanceSummaryAsync(organizationId, userId, propertyId, kind, cancellationToken);

        var today = await ReadWorkflowLocalTodayAsync(userId, clientTimeZone);
        var properties = await _dataContext.Properties.AsNoTracking()
            .Where(property => property.OrganizationId == organizationId && !property.IsDeleted &&
                (!propertyId.HasValue || property.Id == propertyId))
            .OrderBy(property => property.Name).ThenBy(property => property.Id)
            .Select(property => new PortfolioProperty(property.Id, property.Name, property.StreetAddress, property.Units.Count,
                property.Units.Any(unit => unit.RentalMode == ERentalMode.LongTerm)))
            .ToListAsync(cancellationToken);
        var leases = await ReadCurrentPortfolioLeasesAsync(organizationId, propertyId, today, cancellationToken);
        var now = DateTime.UtcNow;
        if (kind == PortfolioRead.Expirations)
            return BuildPortfolioExpirations(input, propertyId, today, properties, leases, now);

        var currentUnits = leases.DistinctBy(lease => lease.UnitId).ToList();
        var knownRentLeases = currentUnits.Where(lease => lease.Rent.HasValue).ToList();
        var monthlyRent = knownRentLeases.Sum(lease => RentCalculator.MonthlyEquivalent(lease.Rent, lease.Frequency));
        var completeRent = knownRentLeases.Count == currentUnits.Count;
        var estimatedRent = knownRentLeases.Any(lease => !string.IsNullOrWhiteSpace(lease.Frequency) &&
            !string.Equals(lease.Frequency.Trim(), "monthly", StringComparison.OrdinalIgnoreCase));
        var monthlyRentLabel = $"{FormatMoney(monthlyRent)}{(estimatedRent ? " (monthly equivalent)" : string.Empty)}";
        var response = new WrenChatResponseDto { Sources = [BuildSource("portfolio", now), BuildSource("leases-applications", now)] };
        if (kind is PortfolioRead.RentRoll or PortfolioRead.AverageRent)
        {
            response.ConversationTitle = kind == PortfolioRead.RentRoll ? "Monthly rent roll" : "Average monthly rent";
            response.Content = kind == PortfolioRead.RentRoll
                ? $"The monthly rent roll is {monthlyRentLabel} across {CountLabel(currentUnits.Count, "currently leased unit")}."
                : knownRentLeases.Count == 0
                    ? "There are no currently leased units with a recorded rent to average."
                    : $"Average monthly rent is {FormatMoney(monthlyRent / knownRentLeases.Count)} per leased unit{(estimatedRent ? " (monthly equivalent)" : string.Empty)}.";
            if (!completeRent) response.Content += $" Rent is missing for {CountLabel(currentUnits.Count - knownRentLeases.Count, "leased unit")}, so the amount covers recorded rent only.";
            return new(response, []);
        }

        var collection = await _rentCollectionService.GetRentCollection(organizationId, propertyId, includeLifetime: true);
        var overdue = collection is { Success: true, Data.RentRecords: { } records }
            ? records.Where(record => record.RentDueIsOverdue && record.OverdueAmount > 0 &&
                (!propertyId.HasValue || record.PropertyId == propertyId)).ToList() : null;
        if (overdue != null) response.Sources.Add(BuildSource(RentCollectionSourceKind, now));
        if (kind == PortfolioRead.OverdueRatio)
        {
            response.ConversationTitle = "Overdue rent as share of rent roll";
            response.Content = overdue == null ? "I couldn’t check overdue rent right now."
                : !completeRent || monthlyRent <= 0 ? "I can’t calculate that percentage without a complete, positive monthly rent roll."
                : $"{FormatMoney(overdue.Sum(row => row.OverdueAmount))} in overdue rent is {(overdue.Sum(row => row.OverdueAmount) / monthlyRent * 100m).ToString("0.0", CultureInfo.InvariantCulture)}% of the {monthlyRentLabel} monthly rent roll.";
            return new(response, []);
        }

        var open = OpenPortfolioMaintenance(organizationId, userId, propertyId);
        var urgent = UrgentMaintenanceRequests(open);
        var urgentCount = await urgent.CountAsync(cancellationToken);
        var urgentRows = await ReadPortfolioMaintenanceRowsAsync(urgent, cancellationToken);
        var expiring = UpcomingPortfolioLeases(leases, today, 90);
        var occupied = leases.Select(lease => lease.PropertyId).ToHashSet();
        var vacantProperties = properties.Where(property => property.HasLongTermUnits && !occupied.Contains(property.Id)).ToList();
        var propertyNames = properties.ToDictionary(property => property.Id, property => property.Label);
        var display = properties.Select(property => (string?)property.Label).ToList();
        display.AddRange(urgentRows.Select(row => row.PropertyLabel));

        var overdueText = overdue is not { Count: > 0 } ? null
            : $"{FormatMoney(overdue.Sum(record => record.OverdueAmount))} in overdue rent across {CountLabel(overdue.Count, "lease")}: " +
                DescribeSubset(overdue.OrderByDescending(record => record.OverdueAmount).ToList(), 6,
                    record => $"{DisplayPropertyName(record.PropertyName)} ({FormatMoney(record.OverdueAmount)})") + ".";
        if (overdue != null) display.AddRange(overdue.Select(row => DisplayPropertyName(row.PropertyName)));
        var urgentText = urgentCount == 0 ? null : $"{CountLabel(urgentCount, "urgent maintenance request")}: " +
            DescribeSubset(urgentRows, 4, row => $"{row.RequestLabel} at {row.PropertyLabel}{RequestNumber(row)}", urgentCount) + ".";
        var renewalText = expiring.Count == 0 ? null
            : $"{CountLabel(expiring.Count, "lease")} expiring in the next 90 days: " + DescribeSubset(expiring, 4,
                lease => $"{propertyNames[lease.PropertyId]} ({lease.EndDate:MMM d, yyyy})") + ".";
        var vacancyText = vacantProperties.Count == 0 ? null
            : $"{CountLabel(vacantProperties.Count, "property", "properties")} without an active lease: " +
                DescribeSubset(vacantProperties, 6, property => property.Label) + ".";
        response.Sources = [BuildSource("portfolio", now), BuildSource("maintenance", now),
            BuildSource(overdue == null ? "leases-applications" : RentCollectionSourceKind, now)];
        var maintenanceAccess = new MaintenanceAccess(urgentRows.Select(row => row.Id).ToArray(), []);
        const string rentUnavailable = "I couldn’t check overdue rent right now.";
        if (kind == PortfolioRead.Risks)
        {
            response.ConversationTitle = "Portfolio risks";
            (string Label, string? Detail)[] risks =
            [
                ("Overdue rent", overdueText),
                ("Urgent maintenance", urgentText),
                ("Upcoming renewals", renewalText),
                ("Vacancies", vacancyText)
            ];
            var ranked = string.Join('\n', risks.Where(risk => risk.Detail != null)
                .Select((risk, index) => $"{index + 1}. {risk.Label}. {risk.Detail}"));
            response.Content = overdue == null
                ? ranked.Length == 0 ? rentUnavailable : $"{ranked}\n\n{rentUnavailable}"
                : ranked.Length == 0 ? "I found no overdue rent, urgent maintenance, upcoming lease expirations, or vacancies in this scope." : ranked;
            return new(response, display, maintenanceAccess);
        }

        var openCount = await open.CountAsync(cancellationToken);
        var tenantCount = await _dataContext.Tenants.AsNoTracking().CountAsync(tenant => tenant.OrganizationId == organizationId &&
            !tenant.IsDeleted && (!propertyId.HasValue || tenant.Unit != null && tenant.Unit.PropertyId == propertyId ||
                tenant.TenantLeases.Any(link => !link.Lease.IsDeleted && link.Lease.Unit.PropertyId == propertyId &&
                    link.Lease.OrganizationId == organizationId)), cancellationToken);
        var leaseCount = CountLabel(leases.Count, "active lease");
        var intro = $"You have {CountLabel(properties.Count, "property", "properties")}, {CountLabel(properties.Sum(property => property.UnitCount), "unit")}, {leaseCount}, and {CountLabel(tenantCount, "tenant")}. Monthly rent roll is {monthlyRentLabel}{(completeRent ? "." : " from recorded rents only.")} ";
        response.ConversationTitle = "Portfolio summary";
        response.Content = intro + (overdueText ?? (overdue == null ? rentUnavailable : "There is no overdue rent.")) +
            $" {CountLabel(openCount, "open maintenance request")}." + (urgentText == null ? "" : $" {urgentText}") +
            $" {renewalText ?? "No current leases expire in the next 90 days."}" +
            $" {vacancyText ?? "No properties without an active lease."}";
        properties = properties.OrderByDescending(property => occupied.Contains(property.Id))
            .ThenBy(property => property.Name, StringComparer.OrdinalIgnoreCase).ThenBy(property => property.Id).ToList();
        var leasesByProperty = leases.ToLookup(lease => lease.PropertyId);
        response.Items = properties.Take(WrenDataBoundary.MaxItems).Select(property =>
        {
            var propertyLeases = leasesByProperty[property.Id].ToList();
            var propertyUnits = propertyLeases.DistinctBy(lease => lease.UnitId).ToList();
            var rent = propertyUnits.Count == 0 ? null : propertyUnits.All(lease => lease.Rent.HasValue)
                ? FormatMoney(propertyUnits.Sum(lease => RentCalculator.MonthlyEquivalent(lease.Rent, lease.Frequency))) : "Rent incomplete";
            return new WrenResultItemDto { Title = property.Label,
                Detail = $"{CountLabel(property.UnitCount, "unit")} · {CountLabel(propertyLeases.Count, "active lease")}", Value = rent };
        }).ToList();
        return new(response, display, maintenanceAccess, properties.Take(WrenDataBoundary.MaxItems).Select(property => property.Id).ToArray());
    }

    private async Task<List<PortfolioLease>> ReadCurrentPortfolioLeasesAsync(long organizationId, long? propertyId, DateTime today,
        CancellationToken cancellationToken)
    {
        return await _dataContext.Leases.AsNoTracking().Where(LeaseOccupancy.ActiveOn(today))
            .Where(lease => lease.Unit.Property.OrganizationId == organizationId && !lease.Unit.Property.IsDeleted &&
                (lease.OrganizationId == organizationId || lease.OrganizationId == null) &&
                lease.Unit.RentalMode == ERentalMode.LongTerm &&
                (!propertyId.HasValue || lease.Unit.PropertyId == propertyId))
            .OrderBy(lease => lease.UnitId).ThenBy(lease => lease.EndDate != null && lease.EndDate.Value.Date == today.Date ? 0 : 1)
            .ThenByDescending(lease => lease.StartDate).ThenByDescending(lease => lease.Id)
            .Select(lease => new PortfolioLease(lease.Id, lease.UnitId, lease.Unit.PropertyId, lease.RentAmount,
                lease.RentFrequency, lease.EndDate)).ToListAsync(cancellationToken);
    }

    private static PortfolioReadResponse BuildPortfolioExpirations(string input, long? propertyId, DateTime today, List<PortfolioProperty> properties,
        List<PortfolioLease> leases, DateTime now)
    {
        var window = ExpirationWindow.Match(input);
        var days = window.Success && int.TryParse(window.Groups["days"].Value, out var parsed) ? parsed : 90;
        var upcoming = UpcomingPortfolioLeases(leases, today, days);
        var names = properties.ToDictionary(property => property.Id, property => property.Label);
        var content = upcoming.Count == 0 ? $"No current leases expire in the next {days} days."
            : $"{CountLabel(upcoming.Count, "lease")} {(upcoming.Count == 1 ? "expires" : "expire")} in the next {days} days: " +
                DescribeSubset(upcoming, WrenDataBoundary.MaxItems, lease => $"{names[lease.PropertyId]} on {lease.EndDate:MMM d, yyyy}") + ".";
        var openRenewals = ViewNavigationIntent.IsMatch(input);
        var route = "/landlord/leases?view=renewals";
        if (days != 90) route += FormattableString.Invariant($"&days={days}");
        if (propertyId.HasValue) route += FormattableString.Invariant($"&propertyId={propertyId}");
        return new(new()
        {
            Content = content,
            ConversationTitle = "Upcoming lease expirations",
            Navigation = openRenewals ? new() { Route = route, Explicit = true } : null,
            Sources = [BuildSource("leases-applications", now)],
            Items = upcoming.Take(WrenDataBoundary.MaxItems).Select(lease => new WrenResultItemDto
            {
                Title = names[lease.PropertyId], Detail = $"Lease #{lease.Id} · {lease.EndDate:MMM d, yyyy}",
                Value = $"{(lease.EndDate!.Value.Date - today.Date).Days} days"
            }).ToList()
        }, names.Values.Cast<string?>().ToList());
    }

    private static List<PortfolioLease> UpcomingPortfolioLeases(IEnumerable<PortfolioLease> leases, DateTime today, int days) =>
        leases.Where(lease => lease.EndDate.HasValue && lease.EndDate.Value.Date <= today.Date.AddDays(days))
            .OrderBy(lease => lease.EndDate).ThenBy(lease => lease.Id).ToList();

    private IQueryable<MaintenanceRequest> OpenPortfolioMaintenance(long organizationId, long userId, long? propertyId) =>
        VisibleMaintenance(organizationId, userId, propertyId)
            .Where(request => request.Status != EMaintenanceStatus.Resolved && request.Status != EMaintenanceStatus.Cancelled);

    private static IQueryable<MaintenanceRequest> UrgentMaintenanceRequests(IQueryable<MaintenanceRequest> requests) =>
        requests.Where(request => request.Urgency == MaintenanceUrgency.Emergency ||
            request.Urgency == MaintenanceUrgency.Urgent || request.Priority == EMaintenancePriority.High);

    private static Task<List<PortfolioMaintenance>> ReadPortfolioMaintenanceRowsAsync(IQueryable<MaintenanceRequest> query,
        CancellationToken cancellationToken) => query
        .OrderByDescending(request => request.Urgency).ThenByDescending(request => request.Priority)
        .ThenByDescending(request => request.UpdatedAt).ThenByDescending(request => request.Id)
        .Take(WrenDataBoundary.MaxItems)
        .Select(request => new PortfolioMaintenance(request.Id, request.Property.Name, request.Property.StreetAddress,
            request.Title, request.Status, request.Priority))
        .ToListAsync(cancellationToken);

    private async Task<PortfolioReadResponse> ReadOpenMaintenanceSummaryAsync(long organizationId, long userId,
        long? propertyId, PortfolioRead kind, CancellationToken cancellationToken)
    {
        var query = OpenPortfolioMaintenance(organizationId, userId, propertyId);
        if (kind == PortfolioRead.HighPriorityMaintenance) query = query.Where(request => request.Priority == EMaintenancePriority.High);
        if (kind == PortfolioRead.UrgentMaintenance) query = UrgentMaintenanceRequests(query);
        var total = await query.CountAsync(cancellationToken);
        var rows = await ReadPortfolioMaintenanceRowsAsync(query, cancellationToken);
        var targets = await query.Select(row => new { row.PropertyId, row.Property.Name, row.Property.StreetAddress }).Distinct()
            .OrderBy(row => row.Name).ThenBy(row => row.PropertyId).Take(WrenDataBoundary.MaxItems + 1).ToListAsync(cancellationToken);
        var labels = targets.Select(row => SafeMaintenanceLabel(row.Name, true) ?? SafeMaintenanceLabel(row.StreetAddress, true) ?? "Unnamed property").ToList();
        var (subject, title) = kind switch
        {
            PortfolioRead.HighPriorityMaintenance => ("high-priority maintenance request", "High-priority maintenance"),
            PortfolioRead.UrgentMaintenance => ("urgent maintenance request", "Urgent maintenance"),
            _ => ("open maintenance request", "Open maintenance")
        };
        var count = CountLabel(total, subject);
        if (kind == PortfolioRead.HighPriorityMaintenance)
            count = $"{CountLabel(total, "urgent maintenance request")} at high priority";
        if (kind == PortfolioRead.OpenMaintenance && total > 0)
        {
            var urgentCount = await UrgentMaintenanceRequests(query).CountAsync(cancellationToken);
            count += $", including {CountLabel(urgentCount, "urgent maintenance request")}";
        }
        var details = kind == PortfolioRead.OpenMaintenance
            ? DescribeSubset(labels, WrenDataBoundary.MaxItems, label => label)
            : DescribeSubset(rows, WrenDataBoundary.MaxItems, row => $"{row.RequestLabel} at {row.PropertyLabel}{RequestNumber(row)}", total);
        var content = total == 0 ? $"There are no {subject}s in this scope."
            : $"There {(total == 1 ? "is" : "are")} {count}: {details}.";
        if (kind == PortfolioRead.OpenMaintenance && total > rows.Count) content += $" Showing {rows.Count} of {total} requests.";
        return new(new()
        {
            Content = content, ConversationTitle = title,
            Sources = [BuildSource("maintenance", DateTime.UtcNow)],
            Items = rows.Select(row => new WrenResultItemDto
            {
                Title = row.PropertyLabel, Detail = $"{row.RequestLabel}{RequestNumber(row)} · {row.Status}", Value = row.Priority.ToString()
            }).ToList()
        }, labels.Concat(rows.Select(row => row.PropertyLabel)).Cast<string?>().ToList(),
            new MaintenanceAccess(rows.Select(row => row.Id).ToArray(), []));
    }

    private async Task<PortfolioReadResponse> ReadUpcomingChecklistsAsync(long organizationId, long? propertyId, string input,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var movingIn = Regex.IsMatch(input, @"\bmove[- ]in\b", ReadPhraseOptions);
        var movingOut = Regex.IsMatch(input, @"\bmove[- ]out\b", ReadPhraseOptions);
        var query = _dataContext.LeaseTransitionChecklists.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.Property.OrganizationId == organizationId &&
                !item.Property.IsDeleted && (!propertyId.HasValue || item.PropertyId == propertyId) &&
                item.HandoffPickupAt >= now && (item.Lease == null || !item.Lease.IsDeleted &&
                    item.Lease.OrganizationId == organizationId && item.Lease.Unit.PropertyId == item.PropertyId) &&
                (movingIn == movingOut || item.Phase == (movingIn ? ELeaseTransitionPhase.MoveIn : ELeaseTransitionPhase.MoveOut)));
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(item => item.HandoffPickupAt).ThenBy(item => item.Id).Take(WrenDataBoundary.MaxItems)
            .Select(item => new { item.Id, item.Phase, item.Property.Name, item.Property.StreetAddress, item.HandoffPickupAt })
            .ToListAsync(cancellationToken);
        var cards = rows.Select(item =>
        {
            var date = item.HandoffPickupAt!.Value;
            var label = SafeMaintenanceLabel(item.Name, true) ?? SafeMaintenanceLabel(item.StreetAddress, true) ?? "Unnamed property";
            return new WrenResultItemDto { Title = label,
                Detail = $"{(item.Phase == ELeaseTransitionPhase.MoveIn ? "Move-in" : "Move-out")} checklist #{item.Id}",
                Value = date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) };
        }).ToList();
        return new(new()
        {
            Content = total == 0 ? "I don’t see any upcoming scheduled checklist handoffs in this scope."
                : $"I found {CountLabel(total, "upcoming scheduled checklist handoff")}: " +
                    DescribeSubset(cards, WrenDataBoundary.MaxItems, card => $"{card.Title} on {card.Value}", total) + ".",
            ConversationTitle = "Upcoming checklists", Items = cards,
            Sources = [new() { Kind = "checklists", Label = "Checklists", WorkflowRoute = "/landlord/checklists", RetrievedAtUtc = now.UtcDateTime }]
        }, cards.Select(card => (string?)card.Title).ToList());
    }

    private static string RequestNumber(PortfolioMaintenance request) => FormattableString.Invariant($" (MR-{request.Id})");
    private static string CountLabel(int count, string singular, string? plural = null) => $"{count} {(count == 1 ? singular : plural ?? singular + "s")}";

    private static string DescribeSubset<T>(IReadOnlyList<T> rows, int limit, Func<T, string> label, int? total = null)
    {
        var count = total ?? rows.Count;
        var displayed = Math.Min(limit, rows.Count);
        return string.Join(", ", rows.Take(displayed).Select(label)) + (count > displayed ? $", and {count - displayed} more" : "");
    }

    private static int? PropertyOrdinal(string input)
    {
        var match = OrdinalPropertyRead.Match(input);
        if (!match.Success) return null;
        var ordinal = match.Groups["ordinal"].Value.ToLowerInvariant();
        return char.IsAsciiDigit(ordinal[0]) ? ordinal[0] - '1' : Array.IndexOf(
            new[] { "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth" }, ordinal);
    }

    private static long[]? ReadPortfolioPropertyIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || !json.Contains(PortfolioPropertyListReceiptKey, StringComparison.Ordinal)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(PortfolioPropertyListReceiptKey, out var ids) && ids.ValueKind == JsonValueKind.Array
                ? ids.Deserialize<long[]>() : null;
        }
        catch (JsonException) { return null; }
    }
}
