using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Dtos.RentCollection;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;
using brownstone_hub_api.Services.Payments;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.RegularExpressions;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private static readonly Regex LeaseReference = new(
        @"\blease\s*(?:#|number\s*)?(?<id>\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LandlordViewPaymentReference = new(
        @"\b(?:payment|rent payment)\s*(?:#|number\s*)?(?<id>\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CleanPageRequest = new(
        @"^\s+(?:(?:my|the|recent)\s+)*(?<page>leases|(?:rent\s+)?payments|rent\s+collection|properties|portfolio)\s*(?:page)?[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LeaseHistoryRequest = new(
        @"\b(?:lease\s+)?(?:history|activity|timeline)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PaymentHistoryRequest = new(
        @"\b(?:payments?|(?:payment|rent)\s+history)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LeaseChargeRequest = new(@"\b(?:charges?|ledger)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LeaseDepositAmountQuestion = new(@"^\s*how\s+much\b[^.!?]*\bdeposits?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex RentCollectionRequest = new(
        @"\b(?:rent\s+collection|collections?|overdue\s+rent)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SpecificReadIntent = new(
        @"\b(?:details?|history|activity|timeline|ledger|charges?|what(?:['’]s|\s+is)|tell\s+me\s+about)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex UnsupportedMutationIntent = new(
        @"\b(?:delete|remove|create|add|change|edit|update|cancel|terminate|end|renew)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LeaseEndDateQuestion = new(
        @"^\s*(?:when\s+(?:does|will|did)\s+lease\s*(?:#|number\s*)?\d+\s+(?:end|expire|finish)|(?:what['’]s|what\s+is)\s+the\s+(?:end|expiration)\s+date\s+(?:for|of)\s+lease\s*(?:#|number\s*)?\d+)\s*[?.!]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>
    /// Resolves the ordinary landlord pages Wren may open. Routes are built from verified record
    /// identifiers and are deliberately kept separate from model output and free-form links.
    /// </summary>
    private async Task<WrenChatResponseDto?> TryResolveLandlordViewAsync(
        WrenConversation conversation, long? contextPropertyId, string input, CancellationToken cancellationToken)
    {
        var organizationId = conversation.OrganizationId;
        var userId = conversation.UserId;
        var conversationPropertyId = conversation.PropertyId;
        var viewIntent = ViewNavigationIntent.Match(input);
        var explicitNavigation = viewIntent.Groups["explicit"].Success;
        var asksEndDate = LeaseEndDateQuestion.IsMatch(input);
        var readsRecord = viewIntent.Success || SpecificReadIntent.IsMatch(input) || asksEndDate || LeaseDepositAmountQuestion.IsMatch(input);
        var mutationIntent = !asksEndDate && UnsupportedMutationIntent.IsMatch(input);
        var leaseMatch = LeaseReference.Match(input);
        var paymentMatch = LandlordViewPaymentReference.Match(input);
        if (!mutationIntent && !paymentMatch.Success && leaseMatch.Success && readsRecord && long.TryParse(leaseMatch.Groups["id"].Value, out var leaseId))
        {
            if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadLeasesApplications, organizationId, userId, cancellationToken)).IsAvailable)
                return null;
            var lease = await _leaseRepository.GetLeaseById(leaseId, organizationId, cancellationToken);
            if (lease == null || lease.IsDeleted || conversationPropertyId.HasValue && lease.PropertyId != conversationPropertyId.Value)
                return NotFound("I couldn't find that lease in this chat's property scope.");

            var paymentHistory = PaymentHistoryRequest.IsMatch(input);
            var leaseCharges = LeaseChargeRequest.IsMatch(input);
            var leaseHistory = !paymentHistory && !leaseCharges && LeaseHistoryRequest.IsMatch(input);
            var route = FormattableString.Invariant($"/landlord/leases/{lease.Id}") +
                (leaseCharges ? "/charges" : paymentHistory ? "/payment-history" : leaseHistory ? "/activity" : "");
            var response = BuildLeaseViewResponse(lease, route, paymentHistory, leaseHistory, viewIntent.Success,
                explicitNavigation);
            if (lease.PropertyId > 0) response.VerifiedResponsePropertyId = lease.PropertyId;
            if (asksEndDate)
            {
                response.Content = lease.EndDate is { } endDate
                    ? $"Lease #{lease.Id} ends on {endDate.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)}."
                    : $"Lease #{lease.Id} has no recorded end date.";
                return response;
            }
            if (!paymentHistory && !leaseCharges && !leaseHistory)
                await AddLeaseDepositDetailsAsync(response, lease, organizationId, input, cancellationToken);
            if (paymentHistory || leaseCharges || leaseHistory) response.Items.Clear();
            if (paymentHistory)
                await AddLeasePaymentHistoryAsync(response, lease, cancellationToken);
            if (leaseCharges)
            {
                response.Content = $"Here are the outstanding charges for lease #{lease.Id}.";
                await AddLeaseChargeLedgerAsync(response, lease, organizationId);
            }
            if (leaseHistory)
            {
                await AddLeaseActivityHistoryAsync(response, lease.Id, organizationId, cancellationToken);
                await AddLeasePaymentHistoryAsync(response, lease, cancellationToken);
            }
            return response;
        }

        if (!mutationIntent && paymentMatch.Success && readsRecord && long.TryParse(paymentMatch.Groups["id"].Value, out var paymentId))
        {
            if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadRentPayments, organizationId, userId, cancellationToken)).IsAvailable)
                return null;
            var statedLeaseId = long.TryParse(leaseMatch.Groups["id"].Value, out var leaseReference) ? leaseReference : (long?)null;
            var payment = await _dataContext.Payments.AsNoTracking()
                .Where(row => row.Id == paymentId && (!statedLeaseId.HasValue || row.LeaseId == statedLeaseId) &&
                    !row.Lease.IsDeleted && !row.Lease.Unit.Property.IsDeleted && row.Lease.Unit.Property.OrganizationId == organizationId &&
                    (!conversationPropertyId.HasValue || row.Lease.Unit.PropertyId == conversationPropertyId))
                .Select(row => new { row.Id, row.LeaseId, row.Status, row.Amount, row.PaymentDate, row.Method })
                .SingleOrDefaultAsync(cancellationToken);
            if (payment == null) return NotFound("I couldn't find that payment in this chat's property scope.");

            var route = payment.LeaseId > 0
                ? $"/landlord/leases/{payment.LeaseId}/payment-history"
                : "/landlord/finances?tab=payments";
            var response = new WrenChatResponseDto
            {
                Content = $"Payment #{payment.Id} is {payment.Status}.",
                ResolvedPaymentId = payment.Id,
                ConversationTitle = "Payment details",
                Navigation = viewIntent.Success ? new WrenNavigationDto { Route = route, Explicit = explicitNavigation } : null,
                Sources = [BuildSource("rent-payments", DateTime.UtcNow)]
            };
            response.Items.Add(new WrenResultItemDto { Title = "Amount", Detail = "Recorded payment", Value = payment.Amount.ToString("C") });
            response.Items.Add(new WrenResultItemDto { Title = "Date", Detail = payment.PaymentDate.ToString("D") });
            response.Items.Add(new WrenResultItemDto { Title = "Method", Detail = payment.Method ?? "Not recorded" });
            response.Items.Add(new WrenResultItemDto { Title = "Lease", Detail = payment.LeaseId.ToString() });
            return response;
        }

        var cleanPageRequest = viewIntent.Success ? CleanPageRequest.Match(input[viewIntent.Length..]) : Match.Empty;
        var page = cleanPageRequest.Success ? cleanPageRequest.Groups["page"].Value.ToLowerInvariant() : string.Empty;
        var collectionHistory = RentCollectionRequest.IsMatch(input) && LeaseHistoryRequest.IsMatch(input) && readsRecord && !mutationIntent;

        if (!conversationPropertyId.HasValue && (page is "rent collection" or "leases" or "payments" or "rent payments" || collectionHistory))
        {
            var contextual = await ResolvePropertyReadFocusAsync(conversation, contextPropertyId, AsksAboutPortfolio(input), cancellationToken);
            if (contextual.Error != null) return new() { Content = contextual.Error };
            conversationPropertyId = contextual.Focus?.PropertyId;
        }

        if (page == "rent collection" || collectionHistory)
        {
            if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadRentPayments, organizationId, userId, cancellationToken)).IsAvailable)
                return null;
            var response = new WrenChatResponseDto
            {
                Content = collectionHistory ? "Here’s your recent rent collection history." : "Here’s your current rent collection status.",
                ConversationTitle = "Rent collection",
                Navigation = viewIntent.Success ? new() { Route = PropertyFilteredRoute("/landlord/leases?view=overdue", conversationPropertyId), Explicit = explicitNavigation } : null,
                Sources = [BuildSource(RentCollectionSourceKind, DateTime.UtcNow)]
            };
            if (collectionHistory)
            {
                await AddCollectionHistoryAsync(response, organizationId, conversationPropertyId, cancellationToken);
                if (response.Items.Count == 0) response.Content = "I didn’t find any rent collection history in this chat’s scope.";
            }
            else
            {
                var collection = await _rentCollectionService.GetRentCollection(organizationId, conversationPropertyId, includeLifetime: true);
                if (collection.Success && collection.Data?.Summary is { } summary)
                {
                    response.Metrics.Add(new WrenMetricDto { Label = "Collected this month", Value = summary.CollectedThisMonth.ToString(CultureInfo.InvariantCulture), Money = true });
                    response.Metrics.Add(new WrenMetricDto { Label = "Overdue rent", Value = summary.Overdue.ToString(CultureInfo.InvariantCulture), Money = true });
                }
                else response.Content = "I couldn’t load rent collection totals right now.";
            }
            return response;
        }

        if (page == "leases") return await ReadLeaseListAsync(organizationId, userId, conversationPropertyId, cancellationToken);
        if (page is "payments" or "rent payments") return await ReadRentPaymentListAsync(organizationId, userId, conversationPropertyId, cancellationToken);
        if (explicitNavigation && page is ("properties" or "portfolio"))
            return new() { Content = "Opening your properties.", Navigation = new() { Route = "/landlord/properties", Explicit = true } };

        return null;
    }

    private static WrenChatResponseDto BuildLeaseViewResponse(LoadLeaseDto lease, string route, bool paymentHistory, bool leaseHistory,
        bool includeNavigation, bool explicitNavigation)
    {
        var response = new WrenChatResponseDto
        {
            Content = paymentHistory
                ? $"Here is the payment history for lease #{lease.Id}."
                : leaseHistory
                    ? $"Here is the activity history for lease #{lease.Id}."
                    : $"Here are the details for lease #{lease.Id}.",
            ConversationTitle = "Lease details",
            Navigation = includeNavigation ? new WrenNavigationDto { Route = route, Explicit = explicitNavigation } : null,
            Sources = [BuildSource("leases-applications", DateTime.UtcNow)]
        };
        response.VoiceDisplayValues = [
            SafeMaintenanceLabel(lease.PropertyName, true) ?? "Selected property",
            SafeMaintenanceLabel(lease.UnitName) ?? "Selected unit"
        ];
        response.Items.Add(new WrenResultItemDto { Title = "Property", Detail = lease.PropertyName });
        response.Items.Add(new WrenResultItemDto { Title = "Unit", Detail = lease.UnitName });
        response.Items.Add(new WrenResultItemDto { Title = "Status", Detail = lease.IsActive ? "Active" : "Inactive" });
        var tenants = lease.Tenants.Select(tenant => $"{tenant.Firstname} {tenant.Lastname}".Trim())
            .Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
        response.VoiceDisplayValues = response.VoiceDisplayValues.Concat(tenants).ToArray();
        response.Items.Add(new WrenResultItemDto
        {
            Title = "Tenants",
            Detail = tenants.Length == 0 ? "No tenant on file" : string.Join(", ", tenants)
        });
        if (lease.RentAmount.HasValue)
            response.Items.Add(new WrenResultItemDto { Title = "Rent", Detail = $"Rent {RentCadence(lease.RentFrequency)}",
                Value = lease.RentAmount.Value.ToString("C", CultureInfo.GetCultureInfo("en-US")) });
        if (lease.StartDate.HasValue || lease.EndDate.HasValue)
            response.Items.Add(new WrenResultItemDto { Title = "Term", Detail = $"{lease.StartDate:d} to {lease.EndDate:d}" });
        return response;
    }

    private async Task AddLeaseDepositDetailsAsync(WrenChatResponseDto response, LoadLeaseDto lease, long organizationId, string input,
        CancellationToken cancellationToken)
    {
        var deposits = await ReadDepositChargeSummaryAsync(organizationId, lease.PropertyId, lease.Id, null, cancellationToken);
        if (deposits.Stated > 0)
        {
            response.Items.Add(new WrenResultItemDto { Title = "Stated deposit charges", Detail = "Security, pet, and other lease deposits",
                Value = deposits.Stated.ToString("C", CultureInfo.GetCultureInfo("en-US")) });
            response.Items.Add(new WrenResultItemDto { Title = "Deposit paid", Detail = "Paid against recorded deposit charges",
                Value = deposits.Paid.ToString("C", CultureInfo.GetCultureInfo("en-US")) });
            response.Items.Add(new WrenResultItemDto { Title = "Deposit remaining", Detail = "Still due on recorded deposit charges",
                Value = deposits.Remaining.ToString("C", CultureInfo.GetCultureInfo("en-US")) });
        }
        else if (deposits.ClassifiedReceipts > 0)
            response.Items.Add(new WrenResultItemDto { Title = "Deposit-type payments", Detail = "Finalized payments after recorded refunds and disputes",
                Value = deposits.ClassifiedReceipts.ToString("C", CultureInfo.GetCultureInfo("en-US")) });
        if (Regex.IsMatch(input, @"\bdeposits?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            if (lease.RentAmount is { } rent) response.Content += $" Rent is {FormatMoney(rent)} {RentCadence(lease.RentFrequency)}.";
            if (deposits.Stated > 0)
                response.Content += $" Recorded deposit charges total {Currency(deposits.Stated)}. {Currency(deposits.Paid)} is paid and {Currency(deposits.Remaining)} remains.";
            else if (deposits.ClassifiedReceipts > 0)
                response.Content += $" Finalized deposit-type payments total {Currency(deposits.ClassifiedReceipts)}.";
            else response.Content += " I don’t see a recorded security deposit balance for this lease.";
        }
    }


    private async Task AddLeasePaymentHistoryAsync(WrenChatResponseDto response, LoadLeaseDto lease, CancellationToken cancellationToken)
    {
        var payments = await _paymentRepository.GetRentPaymentsByLeaseId(lease.Id);
        foreach (var payment in payments.OrderByDescending(item => item.PaymentDate).Take(12))
        {
            response.Items.Add(new WrenResultItemDto
            {
                Title = payment.PaymentDate.ToString("MMM d, yyyy"),
                Detail = payment.Status,
                Value = payment.Amount.ToString("C")
            });
        }
    }

    private async Task AddLeaseActivityHistoryAsync(WrenChatResponseDto response, long leaseId, long organizationId,
        CancellationToken cancellationToken)
    {
        var entries = await _dataContext.LeaseHistories.AsNoTracking()
            .Where(entry => entry.OrganizationId == organizationId && entry.OriginalLeaseId == leaseId)
            .OrderByDescending(entry => entry.ArchivedAt)
            .Take(12)
            .Select(entry => new { entry.ArchivedAt, entry.StartDate, entry.EndDate, entry.RentAmount })
            .ToListAsync(cancellationToken);
        foreach (var entry in entries)
        {
            response.Items.Add(new WrenResultItemDto
            {
                Title = entry.ArchivedAt.ToString("MMM d, yyyy"),
                Detail = $"Archived term {entry.StartDate:d} to {entry.EndDate:d}",
                Value = entry.RentAmount.ToString("C")
            });
        }
    }

    private async Task AddLeaseChargeLedgerAsync(WrenChatResponseDto response, LoadLeaseDto lease, long organizationId)
    {
        var charges = await new LeaseChargeLedger(_dataContext).ForLandlord(lease.Id, organizationId);
        foreach (var charge in charges?.Where(charge => charge.Remaining > 0).Take(12) ?? [])
        {
            response.Items.Add(new WrenResultItemDto
            {
                Title = charge.Title,
                Detail = charge.DueDate.HasValue ? $"Due {charge.DueDate.Value:d}" : "No due date",
                Value = charge.Remaining.ToString("C")
            });
        }
    }

    private async Task AddCollectionHistoryAsync(WrenChatResponseDto response, long organizationId, long? propertyId,
        CancellationToken cancellationToken)
    {
        var actions = _dataContext.CollectionsAgentActions.AsNoTracking()
            .Where(action => action.OrganizationId == organizationId && action.Lease != null && !action.Lease.IsDeleted);
        if (propertyId.HasValue)
            actions = actions.Where(action => action.Lease!.Unit.PropertyId == propertyId.Value);

        var rows = await actions.OrderByDescending(action => action.CreatedAt)
            .Take(12)
            .Select(action => new { action.ActionType, action.Message, action.CreatedAt, action.IsManual, action.EmailSent })
            .ToListAsync(cancellationToken);
        foreach (var action in rows)
        {
            var channel = action.EmailSent ? "email sent" : "in-app action";
            response.Items.Add(new WrenResultItemDto
            {
                Title = action.CreatedAt.ToString("MMM d, yyyy"),
                Detail = $"{action.ActionType} · {channel}{(action.IsManual ? " · manual" : string.Empty)}",
                Value = action.Message
            });
        }
    }

    private async Task<WrenChatResponseDto?> ReadLeaseListAsync(long organizationId, long userId, long? propertyId,
        CancellationToken cancellationToken)
    {
        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadLeasesApplications, organizationId, userId, cancellationToken)).IsAvailable) return null;
        var leases = await _dataContext.Leases.AsNoTracking()
            .Where(lease => !lease.IsDeleted && !lease.Unit.Property.IsDeleted && lease.Unit.Property.OrganizationId == organizationId &&
                (!propertyId.HasValue || lease.Unit.PropertyId == propertyId))
            .OrderByDescending(lease => lease.IsActive).ThenByDescending(lease => lease.Id).Take(WrenDataBoundary.MaxItems)
            .Select(lease => new { lease.Id, lease.Unit.Property.Name, Unit = lease.Unit.Name, lease.IsActive, lease.RentAmount })
            .ToListAsync(cancellationToken);
        return new()
        {
            Content = leases.Count > 0 ? "Here are your most recent leases, with active leases first." : "I didn’t find any leases in this chat’s scope.",
            ConversationTitle = "Leases",
            Navigation = new() { Route = PropertyTabRoute("/landlord/leases", propertyId, "leases"), Explicit = true },
            Sources = [BuildSource("leases-applications", DateTime.UtcNow)],
            Items = leases.Select(lease => new WrenResultItemDto
            {
                Title = $"Lease #{lease.Id} · {lease.Name} {lease.Unit}".TrimEnd(), Detail = lease.IsActive ? "Active" : "Inactive",
                Value = lease.RentAmount?.ToString("C", CultureInfo.GetCultureInfo("en-US"))
            }).ToList(),
            VoiceDisplayValues = leases.SelectMany(lease => new[] { SafeMaintenanceLabel(lease.Name, true), SafeMaintenanceLabel(lease.Unit) }).ToArray()
        };
    }

    private async Task<WrenChatResponseDto?> ReadRentPaymentListAsync(long organizationId, long userId, long? propertyId,
        CancellationToken cancellationToken)
    {
        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadRentPayments, organizationId, userId, cancellationToken)).IsAvailable) return null;
        var payments = await _dataContext.Payments.AsNoTracking()
            .Where(payment => payment.FeeId == null && payment.DepositId == null && !payment.Lease.IsDeleted &&
                !payment.Lease.Unit.Property.IsDeleted && payment.Lease.Unit.Property.OrganizationId == organizationId &&
                (!propertyId.HasValue || payment.Lease.Unit.PropertyId == propertyId))
            .OrderByDescending(payment => payment.PaymentDate).ThenByDescending(payment => payment.Id).Take(WrenDataBoundary.MaxItems)
            .Select(payment => new { payment.Id, payment.LeaseId, payment.Amount, payment.PaymentDate, payment.Status })
            .ToListAsync(cancellationToken);
        return new()
        {
            Content = payments.Count > 0 ? "Here are your most recent rent payments." : "I didn’t find any rent payments in this chat’s scope.",
            ConversationTitle = "Rent payments",
            Navigation = new() { Route = PropertyTabRoute("/landlord/finances?tab=payments", propertyId, "payments"), Explicit = true },
            Sources = [BuildSource("rent-payments", DateTime.UtcNow)],
            Items = payments.Select(payment => new WrenResultItemDto
            {
                Title = $"Payment #{payment.Id} · Lease #{payment.LeaseId}", Detail = $"{payment.PaymentDate:MMM d, yyyy} · {payment.Status}",
                Value = payment.Amount.ToString("C", CultureInfo.GetCultureInfo("en-US"))
            }).ToList()
        };
    }

    private static WrenChatResponseDto NotFound(string message) => new() { Content = message, ConversationTitle = "Record not found" };
}
