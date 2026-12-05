using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Tenant;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const RegexOptions TenantDraftPatternOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private const string TenantNamePattern = @"[\p{L}][\p{L}'’.-]*(?:\s+[\p{L}][\p{L}'’.-]*){0,2}";
    private static readonly Regex DirectTenantMessageDraft = new(
        $@"^(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:draft|write)\s+(?:(?:a|an)\s+)?(?:message|note|e-?mail)\s+to\s+(?<recipient>{TenantNamePattern})\s+(?:saying|that)\s+(?<facts>.+)$",
        TenantDraftPatternOptions | RegexOptions.Singleline);
    private static readonly Regex RentTenantFollowUpDraft = new(
        @"^(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:follow\s*up|remind|message)\s+(?:with\s+)?(?:the\s+)?(?:(?<property>[^.!?]+?)\s+)?tenant\s+(?:about|regarding)\s+rent\b",
        TenantDraftPatternOptions);
    private static readonly Regex OverdueTenantEmailDraft = new(
        @"^(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:draft|write)\s+(?:(?:a|an)\s+)?(?:message|note|e-?mail)\s+to\s+(?:the\s+)?tenant\s+(?:at|in|for)\s+(?<property>.+?)\s+(?:about|regarding)\s+(?:(?:the|their)\s+)?(?:overdue|past[- ]due|unpaid)\s+rent\b",
        TenantDraftPatternOptions);
    private static readonly Regex NamedOverdueTenantEmailDraft = new(
        $@"^(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:draft|write)\s+(?:(?:a|an)\s+)?(?:message|note|e-?mail)\s+to\s+(?<recipient>{TenantNamePattern})\s+(?:(?:about|regarding)\s+(?:(?:the|their)\s+)?|(?<requestPayment>asking\s+(?:him|her|them)\s+to\s+pay\s+(?:(?:the|their)\s+)?(?:\$\s*[\d,.]+\s+)?))\s*(?:overdue|past[- ]due|unpaid)\s+rent\s+(?:at|in|for)\s+(?<property>.+?)[.!?]*\s*$",
        TenantDraftPatternOptions);
    private static readonly Regex ReplaceTenantDraft = new(
        @"^(?:please\s+)?replace\s+(?:the|this|that)\s+draft\s+with:\s*(?<body>.+)$",
        TenantDraftPatternOptions | RegexOptions.Singleline);
    private static readonly Regex TenantDraftTone = new(
        @"^(?:please\s+)?(?:make|keep)\s+(?:it|the draft)\s+(?:sound\s+)?(?:more\s+)?(?<tone>professional|formal|friendly|friendlier|warmer|brief|shorter)[.!?]*$",
        TenantDraftPatternOptions);
    private static readonly Regex TenantDraftRecipientReply = new($@"^(?:use\s+)?(?<name>{TenantNamePattern})[.!]*$", TenantDraftPatternOptions);
    private static readonly Regex TenantDraftOtherRequest = new(
        @"^(?:any|anything|what|who|which|where|show|list|open|close|cancel|send|record|delete)\b", TenantDraftPatternOptions);
    private static readonly Regex UsuallyOnTime = new(
        @"\b(?:usually|normally|typically)\s+(?:pay(?:s)?\s+)?on\s+time\b", TenantDraftPatternOptions);

    internal sealed record TenantMessageDraft(long TenantId, long LeaseId, long PropertyId, string RecipientName,
        string Message, bool IsRentFollowUp, decimal? CurrentRentBalance, bool NeedsRecipient = false,
        bool UsuallyPaysOnTime = false, string? PropertyLabel = null, bool RequestsPayment = false);

    private sealed record TenantMessageDraftTurn(WrenChatResponseDto Response, TenantMessageDraft? Draft,
        IReadOnlyList<string?> DisplayValues);

    private async Task<TenantMessageDraftTurn?> TryBuildTenantMessageDraftAsync(long organizationId, long userId,
        long? propertyId, long? conversationPropertyId, long? leaseId, string message,
        TenantMessageDraft? previousDraft, string? clientTimeZone, CancellationToken cancellationToken)
    {
        var direct = DirectTenantMessageDraft.Match(message);
        var rentFollowUp = RentTenantFollowUpDraft.Match(message);
        if (!rentFollowUp.Success) rentFollowUp = OverdueTenantEmailDraft.Match(message);
        var namedRentFollowUp = NamedOverdueTenantEmailDraft.Match(message);
        var replace = ReplaceTenantDraft.Match(message);
        var tone = TenantDraftTone.Match(message);
        var recipientReply = previousDraft is { NeedsRecipient: true } && !TenantDraftOtherRequest.IsMatch(message)
            ? TenantDraftRecipientReply.Match(message) : Match.Empty;
        if (!direct.Success && !rentFollowUp.Success && !namedRentFollowUp.Success &&
            (previousDraft == null || !replace.Success && !tone.Success && !recipientReply.Success)) return null;

        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.DraftLeaseOutreach, organizationId, userId, cancellationToken)).IsAvailable)
            return DraftMessage("You don’t have permission to draft a tenant message.");

        if (direct.Success)
            return await BuildDirectMessageDraftAsync(organizationId, propertyId, leaseId,
                direct.Groups["recipient"].Value, StripDraftStylingRequest(direct.Groups["facts"].Value), cancellationToken);

        if (rentFollowUp.Success || namedRentFollowUp.Success)
        {
            var reference = (namedRentFollowUp.Success ? namedRentFollowUp : rentFollowUp).Groups["property"].Value;
            if (!string.IsNullOrWhiteSpace(reference))
            {
                var mention = await FindNamedPropertyMentionAsync(organizationId, conversationPropertyId, reference, cancellationToken);
                if (mention?.Properties is not [var target])
                    return DraftMessage("Which property should I check for the rent follow-up? Use its name or street address.");
                if (namedRentFollowUp.Success || target.Id != propertyId) leaseId = null;
                propertyId = target.Id;
            }
            if (propertyId is not { } targetProperty)
                return DraftMessage("Which property should I check for the rent follow-up?");
            var recipient = namedRentFollowUp.Success ? namedRentFollowUp.Groups["recipient"].Value : null;
            return await BuildRentFollowUpDraftAsync(organizationId, userId, targetProperty, leaseId, recipient,
                UsuallyOnTime.IsMatch(message), namedRentFollowUp.Groups["requestPayment"].Success, clientTimeZone, cancellationToken);
        }

        if (previousDraft is not { } stored) return null;
        if (propertyId is { } current && stored.PropertyId > 0 && current != stored.PropertyId)
            return DraftMessage("This draft is for a different property. Open that property or start a new draft.");

        if (recipientReply.Success)
        {
            var recipient = recipientReply.Groups["name"].Value;
            return stored.IsRentFollowUp
                ? await BuildRentFollowUpDraftAsync(organizationId, userId, stored.PropertyId, leaseId, recipient,
                    stored.UsuallyPaysOnTime, stored.RequestsPayment, clientTimeZone, cancellationToken)
                : await BuildDirectMessageDraftAsync(organizationId, stored.PropertyId > 0 ? stored.PropertyId : null, leaseId,
                    recipient, stored.Message, cancellationToken);
        }
        if (stored.NeedsRecipient) return DraftMessage("Which tenant should the draft go to?", stored);

        var revised = replace.Success ? replace.Groups["body"].Value.Trim() :
            ReviseTenantDraftTone(stored.Message, tone.Groups["tone"].Value.ToLowerInvariant());
        if (string.IsNullOrWhiteSpace(revised) || revised.Length > EmailMessageLimit)
            return DraftMessage("Enter a message between 1 and 4,000 characters. Draft only. Nothing was sent.", stored);
        return BuildDraftTurn(stored with { Message = revised }, "I updated the draft. Draft only. Nothing was sent.");
    }

    private async Task<TenantMessageDraftTurn> BuildDirectMessageDraftAsync(long organizationId, long? propertyId, long? leaseId, string recipient,
        string facts, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(facts)) return DraftMessage("What should the message say?");
        if (facts.Length > EmailMessageLimit - 100)
            return DraftMessage("The note is too long for a tenant message draft. Please shorten it.");

        var properties = await ReadablePropertyViews(organizationId, propertyId).Select(property => property.Id).ToListAsync(cancellationToken);
        var accessible = properties.ToHashSet();
        var candidates = (await _leaseRepository.GetLeasesByOrganizationId(organizationId, false))
            .Where(lease => lease.IsActive && !lease.IsDeleted && accessible.Contains(lease.PropertyId) &&
                (leaseId == null || lease.Id == leaseId))
            .SelectMany(lease => lease.Tenants.Select(tenant => new { Lease = lease, Tenant = tenant }))
            .Where(row => row.Tenant.IsActive && TenantMatches(recipient, row.Tenant))
            .DistinctBy(row => (row.Lease.Id, row.Tenant.Id))
            .ToList();
        if (candidates.Count != 1)
        {
            var suspended = new TenantMessageDraft(0, 0, propertyId ?? 0, "", facts, false, null, NeedsRecipient: true);
            return DraftMessage(candidates.Count == 0
                ? "I couldn’t match one active tenant. Which tenant do you mean? Use their full name."
                : "I found more than one matching tenant. Which tenant do you mean? Use their full name or open the lease.", suspended);
        }

        var candidate = candidates[0];
        var recipientName = TenantName(candidate.Tenant);
        var sentence = char.ToUpperInvariant(facts[0]) + facts[1..];
        if (sentence[^1] is not ('.' or '?' or '!')) sentence += ".";
        return BuildDraftTurn(new(candidate.Tenant.Id, candidate.Lease.Id, candidate.Lease.PropertyId, recipientName,
            $"{TenantMessageGreeting(candidate.Tenant.Firstname)}\n\n{sentence}\n\nThank you.", false, null));
    }

    private async Task<TenantMessageDraftTurn> BuildRentFollowUpDraftAsync(long organizationId, long userId,
        long propertyId, long? leaseId, string? recipient, bool usuallyOnTime, bool requestsPayment,
        string? clientTimeZone, CancellationToken cancellationToken)
    {
        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadRentPayments, organizationId, userId, cancellationToken)).IsAvailable)
            return DraftMessage("I couldn’t verify rent details for this property.");
        var property = await ReadablePropertyViews(organizationId, propertyId).SingleOrDefaultAsync(cancellationToken);
        if (property == null)
            return DraftMessage("I couldn’t verify rent details for this property.");

        var collection = await _rentCollectionService.GetRentCollection(organizationId, propertyId, includeLifetime: true);
        cancellationToken.ThrowIfCancellationRequested();
        if (collection is not { Success: true, Data.RentRecords: { } records })
            return DraftMessage("I couldn’t check Rent Collection right now. Nothing was sent.");

        var candidates = records.Where(record => record.PropertyId == propertyId && (leaseId == null || record.LeaseId == leaseId))
            .SelectMany(record => record.Tenants.Where(tenant => tenant.IsActive &&
                    (recipient == null || TenantMatches(recipient, tenant)))
                .Select(tenant => new { Record = record, Tenant = tenant }))
            .Where(row => row.Record.RentDueIsOverdue && row.Record.OverdueAmount > 0)
            .DistinctBy(row => (row.Record.LeaseId, row.Tenant.Id))
            .ToList();
        if (candidates.Count > 1)
            return DraftMessage("I found more than one eligible tenant. Which tenant should I draft for? Use their full name.",
                new(0, 0, propertyId, "", "", true, null, NeedsRecipient: true, UsuallyPaysOnTime: usuallyOnTime,
                    RequestsPayment: requestsPayment));
        if (candidates.Count == 0 || candidates[0].Record.ProcessingPaymentCount > 0)
            return DraftMessage("I couldn’t verify an overdue rent balance for the tenant. Nothing was sent.");

        var candidate = candidates[0];
        var propertyLabel = OverdueRentPropertyLabel(property);
        var location = propertyLabel == null ? "" : $" at {propertyLabel}";
        var opening = usuallyOnTime ? "I know you’re usually on time, so I wanted to check in" : "I wanted to check in";
        var paymentRequest = " Please feel free to reach out if you have questions or would like to talk it through.";
        if (requestsPayment)
        {
            var requestedDeadline = (await ReadWorkflowLocalTodayAsync(userId, clientTimeZone)).AddDays(7);
            paymentRequest = $" I’m requesting payment of {FormatMoney(candidate.Record.OverdueAmount)} by {requestedDeadline:MMMM d, yyyy}. If that timing won’t work, please reach out to discuss it.";
        }
        var draft = new TenantMessageDraft(candidate.Tenant.Id, candidate.Record.LeaseId, propertyId, TenantName(candidate.Tenant),
            $"{TenantMessageGreeting(candidate.Tenant.Firstname)}\n\n{opening} about the {FormatMoney(candidate.Record.OverdueAmount)} in overdue rent shown on your lease{location}.{paymentRequest}\n\nThank you.",
            true, candidate.Record.OverdueAmount, UsuallyPaysOnTime: usuallyOnTime, PropertyLabel: propertyLabel,
            RequestsPayment: requestsPayment);
        return BuildDraftTurn(draft, "Here’s a draft based on Rent Collection. Draft only. Nothing was sent.");
    }

    private static string ReviseTenantDraftTone(string message, string tone)
    {
        if (tone is "brief" or "shorter")
            return message.Replace("\n\nThank you.", "", StringComparison.Ordinal);
        if (tone is "warmer" or "friendly" or "friendlier")
            return message.Replace("Hello ", "Hi ", StringComparison.Ordinal)
                .Replace("\n\nThank you.", "\n\nThanks so much.", StringComparison.Ordinal);
        return message.Replace("Hi ", "Hello ", StringComparison.Ordinal)
            .Replace("\n\nThanks so much.", "\n\nThank you.", StringComparison.Ordinal);
    }

    private static TenantMessageDraftTurn BuildDraftTurn(TenantMessageDraft draft, string preface = "Here’s an editable draft. Draft only. Nothing was sent.") =>
        new(new()
        {
            Content = $"{preface}\n\nTo: {draft.RecipientName}\n\n{draft.Message}",
            ConversationTitle = "Tenant message draft",
            Sources = draft.IsRentFollowUp ? [BuildSource(RentCollectionSourceKind, DateTime.UtcNow)] : []
        }, draft, [draft.RecipientName, draft.PropertyLabel]);

    private static TenantMessageDraftTurn DraftMessage(string content, TenantMessageDraft? draft = null) =>
        new(new() { Content = content, ConversationTitle = "Tenant message draft" }, draft, []);

    private static bool TenantMatches(string requested, LoadTenantDto tenant)
    {
        var wanted = NormalizeForMatch(requested);
        return wanted == NormalizeForMatch(TenantName(tenant)) || wanted == NormalizeForMatch(tenant.Firstname);
    }

    private static string TenantName(LoadTenantDto tenant) => JoinTenantMessageName(tenant.Firstname, tenant.Lastname);

    private static string JoinTenantMessageName(string? first, string? last) => $"{first?.Trim()} {last?.Trim()}".Trim();

    private static string TenantMessageGreeting(string? firstName) => string.IsNullOrWhiteSpace(firstName)
        ? "Hello," : $"Hello {firstName.Trim()},";

    private static string StripDraftStylingRequest(string value) => Regex.Replace(value,
        @"\s*(?:[.?!]\s*)?(?:make\s+it|keep\s+it)\s+(?:sound\s+)?(?:professional|friendly|polite|brief)[.?!]*\s*$",
        string.Empty, TenantDraftPatternOptions).Trim();
}
