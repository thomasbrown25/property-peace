using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.Conversations;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const int MaxMaintenanceRecords = 24;
    private const int MaintenanceContextBudget = 12_000;
    private const string MaintenanceReceiptKey = "_maintenanceAccess";
    private const string MaintenanceDetailsUnavailable = "Maintenance details from this reply are no longer available to your account.";
    private const string MaintenanceRequestNotFound = "I couldn’t find that maintenance request in this chat’s scope. Open it or check its request number.";
    private static readonly Regex MaintenancePrivateText = new(
        @"https?://[^\s<>]+|\b(?:(?:(?:door|gate|entry|access|lock\s?box|alarm|keypad)\s+)?(?:PIN|passcode)|(?:door|gate|entry|access|lock\s?box|alarm|keypad)\s+(?:code|combination))\s*(?:is\b|[:=#-])?\s*['""#]?[\w-]{3,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex MaintenanceDisplayToken = new(@"\bWREN_MAINT_LABEL_\d+\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex MaintenanceRequestSubject = new(
        @"\b(?:maintenance|repair)\s+(?:requests?|tickets?)\b|\b(?:this|that|current|selected)\s+(?:request|ticket)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MaintenanceListQuestion = new(
        @"\b(?:requests|tickets|portfolio|all\s+(?:open\s+)?(?:maintenance|repairs))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex CasualOpenMaintenanceQuestion = new(
        @"\b(?:anything\s+still\s+(?:broke|broken)|what(?:['’]s|\s+is)\s+still\s+up\s+in\s+the\s+air|(?:open|unresolved)\s+(?:(?:maintenance|repair)\s+)?(?:tickets?|requests?))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex UnassignedMaintenanceQuestion = new(
        @"\b(?:tickets?\s+nobody(?:['’]s|\s+has)?\s+picked\s+up|unassigned\s+(?:(?:maintenance|repair)\s+)?(?:tickets?|requests?))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MaintenancePropertyQuestion = new(
        @"\b(?:which|what)\s+property\s+(?:is|was|does|did|for)\b|\bproperty\s+(?:name|address)\s+(?:for|of|on)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MaintenancePropertyFollowUp = new(
        @"\b(?:which|what)\s+property\s+(?:is|was|does|did)\s+(?:it|this|that)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MaintenanceReferenceSubject = new(
        @"\b(?:requests?|tickets?)\b|\bMR[\s-]+[0-9]+\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MaintenanceDetailFollowUp = new(
        @"^\s*(?:(?:ok(?:ay)?|alright|so|and|yeah|uh)[,.]?\s+)?(?:(?:what(?:['’]s|\s+is)|show me|tell me)\s+(?:its\s+|the\s+)?(?:current\s+)?status(?:\s+(?:of|on|for)\s+(?:it|(?:this|that)(?:\s+one)?))?|(?:how|what)\s+about\s+(?:the\s+)?(?:status|vendor|assignment)|(?:who|which\s+vendor)\s+(?:(?:is|was)\s+)?(?:assigned|handling it)|(?:tell me|what can you tell me)\s+(?:more\s+)?about\s+it|(?:can you\s+)?read\s+(?:it|that)\s+out(?:\s+to me)?)\b[?.!\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly JsonSerializerOptions MaintenanceJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed record MaintenanceDisplayFields(long Id, string? PropertyName, string? StreetAddress, string? Unit,
        string? Vendor, string? TeamMember, string? Contact);

    private sealed record MaintenanceAccess(long[] RequestIds, long[] HistoryIds);
    private sealed record MaintenanceContext(object Data, Dictionary<string, string> DisplayLabels, MaintenanceAccess Access);

    private static MaintenanceAccess? ReadMaintenanceAccess(string? receipt)
    {
        if (string.IsNullOrWhiteSpace(receipt) || !receipt.Contains(MaintenanceReceiptKey, StringComparison.Ordinal)) return null;
        try
        {
            using var document = JsonDocument.Parse(receipt);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(MaintenanceReceiptKey, out var access)
                ? access.Deserialize<MaintenanceAccess>() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<MaintenanceAccess> ReadVisibleMaintenanceAccessAsync(long organizationId, long userId, long? propertyId,
        IEnumerable<MaintenanceAccess?> receipts, CancellationToken cancellationToken)
    {
        var evidence = receipts.OfType<MaintenanceAccess>().ToList();
        if (evidence.Count == 0) return new([], []);
        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadMaintenance, organizationId, userId, cancellationToken)).IsAvailable)
            return new([], []);
        var requestIds = evidence.SelectMany(access => access.RequestIds).Distinct().ToArray();
        var historyIds = evidence.SelectMany(access => access.HistoryIds).Distinct().ToArray();
        var visibleRequests = await VisibleMaintenance(organizationId, userId, propertyId)
            .Where(request => requestIds.Contains(request.Id)).Select(request => request.Id).ToArrayAsync(cancellationToken);
        var visibleHistory = historyIds.Length == 0 ? [] : await VisibleMaintenanceHistory(organizationId, userId, visibleRequests)
            .Where(entry => historyIds.Contains(entry.Id)).Select(entry => entry.Id).ToArrayAsync(cancellationToken);
        return new(visibleRequests, visibleHistory);
    }

    private static bool HasMaintenanceAccess(MaintenanceAccess? required, MaintenanceAccess allowed) => required == null ||
        required.RequestIds.All(allowed.RequestIds.Contains) && required.HistoryIds.All(allowed.HistoryIds.Contains);

    // The Wren action gate establishes active organization membership. Only project records the
    // same actor could open from the landlord UI, and never cross the selected organization/property.
    private IQueryable<MaintenanceRequest> VisibleMaintenance(long organizationId, long userId, long? propertyId) =>
        _dataContext.MaintenanceRequests.AsNoTracking().Where(request =>
            (request.OrganizationId == organizationId || request.OrganizationId == null && request.Property.LandlordId == userId) &&
            request.Property.OrganizationId == organizationId &&
            !request.Property.IsDeleted && (!propertyId.HasValue || request.PropertyId == propertyId) &&
            (request.Property.LandlordId == userId || request.SubmittedByUserId == userId ||
             _dataContext.OrganizationMembers.Any(member => member.OrganizationId == organizationId &&
                 member.UserId == userId && member.IsActive && (member.CanManageMaintenance ||
                     request.AssignedToType == EAssignedToType.OrganizationMember && request.AssignedToUserId == userId))));

    private IQueryable<MaintenanceDisplayFields> MaintenanceLabels(IQueryable<MaintenanceRequest> requests, long organizationId) =>
        requests.Select(request => new MaintenanceDisplayFields(request.Id, request.Property.Name, request.Property.StreetAddress,
            request.Unit != null && request.Unit.PropertyId == request.PropertyId ? request.Unit.Name : request.UnitName,
            request.VendorEntity != null && request.VendorEntity.OrganizationId == organizationId ? request.VendorEntity.Name : null,
            request.AssignedToType == EAssignedToType.Self || request.AssignedToType == EAssignedToType.OrganizationMember
                ? _dataContext.OrganizationMembers.Where(member => member.OrganizationId == organizationId && member.IsActive &&
                        member.UserId == (request.AssignedToUserId ?? request.AssignedByUserId) && member.User != null)
                    .Select(member => member.User!.FirstName + " " + member.User.LastName).FirstOrDefault()
                : null,
            request.AssignedToType == EAssignedToType.OneTimeContact ? request.AssignedContactName : null));

    private static string? SafeMaintenanceLabel(string? value, bool allowAddress = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (value.Length > WrenDataBoundary.MaxExactSensitiveValueLength || MaintenancePrivateText.IsMatch(value)) return null;
        var safe = WrenDataBoundary.Redact(value, WrenRedactionProfile.GeneratedOutput);
        // A property may be named with its street address. Only allow a complete address obtained
        // from an authorized property field; never allow unrelated text next to the address.
        return safe.RedactionCount == 0 || (allowAddress && safe.RedactionCount == 1 && safe.Text == "[ADDRESS]") ? value : null;
    }

    // Only call this with Property.StreetAddress after the caller has completed its authorization check.
    // A stored address can legitimately include a directional or unit suffix that generic redaction
    // does not consume as part of the address token; it is still an approved display value, not free text.
    private static string? SafeAuthorizedPropertyAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (value.Length > WrenDataBoundary.MaxExactSensitiveValueLength || value.Any(char.IsControl) ||
            MaintenancePrivateText.IsMatch(value) || HasUnrecoverableName(value)) return null;
        var redacted = WrenDataBoundary.Redact(value, WrenRedactionProfile.GeneratedOutput);
        var addressSuffix = redacted.Text.Replace("[ADDRESS]", string.Empty, StringComparison.Ordinal);
        return redacted.RedactionCount == 0 || redacted.Text.Contains("[ADDRESS]", StringComparison.Ordinal) && !addressSuffix.Contains('[')
            ? value : null;
    }

    private async Task<List<string?>> ReadMaintenanceDisplayValuesAsync(long organizationId, long userId, long? propertyId, long[] ids,
        CancellationToken cancellationToken)
    {
        if (ids.Length == 0) return [];
        var rows = await MaintenanceLabels(VisibleMaintenance(organizationId, userId, propertyId).Where(request => ids.Contains(request.Id)), organizationId)
            .ToListAsync(cancellationToken);
        return rows.SelectMany(row => new[] { SafeMaintenanceLabel(row.PropertyName, true), SafeMaintenanceLabel(row.StreetAddress, true),
            SafeMaintenanceLabel(row.Unit), SafeMaintenanceLabel(row.Vendor), SafeMaintenanceLabel(row.TeamMember), SafeMaintenanceLabel(row.Contact) })
            .Where(value => value != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task<long?> FindMaintenanceReadRequestAsync(long organizationId, long userId, long? propertyId,
        string? orderNumber, string? questionWithRequestTitle, CancellationToken cancellationToken, long[]? candidateRequestIds = null)
    {
        var visible = VisibleMaintenance(organizationId, userId, propertyId);
        if (candidateRequestIds != null) visible = visible.Where(request => candidateRequestIds.Contains(request.Id));
        if (orderNumber != null)
        {
            var references = await visible.Where(request => request.OrderNumber == orderNumber)
                .Select(request => request.Id).Take(2).ToListAsync(cancellationToken);
            return references.Count == 1 ? references[0] : null;
        }
        if (string.IsNullOrWhiteSpace(questionWithRequestTitle)) return null;

        static IEnumerable<string> Words(string value) => Regex.Matches(value.ToLowerInvariant(), @"[\p{L}\p{N}]+")
            .Select(match => match.Value);
        var question = questionWithRequestTitle.ToLowerInvariant();
        var normalizedQuestion = $" {string.Join(' ', Words(question))} ";
        var titled = visible.Where(request => request.Title != null && request.Title.Length >= 3);
        var literal = await titled.Where(request => question.Contains(request.Title.ToLower()))
            .Select(request => new { request.Id, request.Title }).Take(3).ToListAsync(cancellationToken);
        if (literal.Count == 3) return null;
        var exact = literal.Where(request => normalizedQuestion.Contains($" {string.Join(' ', Words(request.Title))} ", StringComparison.Ordinal))
            .Select(request => request.Id).ToList();
        if (exact.Count > 0) return exact.Count == 1 ? exact[0] : null;

        // Voice often leaves off a descriptive suffix. Only select a partial title if
        // the whole bounded candidate set was checked and there is a unique match.
        const int maxCandidates = 128;
        var candidates = await titled.Select(request => new { request.Id, request.Title })
            .Take(maxCandidates + 1).ToListAsync(cancellationToken);
        if (candidates.Count > maxCandidates) return null;
        int MatchLength(string title)
        {
            var words = Words(title).ToArray();
            for (var length = words.Length; length >= Math.Min(3, Math.Max(1, words.Length)); length--)
                if (normalizedQuestion.Contains($" {string.Join(' ', words.Take(length))} ", StringComparison.Ordinal)) return length;
            return 0;
        }

        var matches = candidates.Select(request => (request.Id, Length: MatchLength(request.Title)))
            .Where(match => match.Length > 0).OrderByDescending(match => match.Length).Take(2).ToList();
        return matches.Count == 1 || matches.Count == 2 && matches[0].Length > matches[1].Length ? matches[0].Id : null;
    }

    private async Task<(string? Property, string? Unit)?> ReadMaintenanceRequestPropertyAsync(long organizationId,
        long userId, long? propertyId, long requestId, CancellationToken cancellationToken)
    {
        var request = await VisibleMaintenance(organizationId, userId, propertyId).Where(request => request.Id == requestId)
            .Select(request => new
            {
                PropertyName = request.Property.Name,
                Address = request.Property.StreetAddress,
                Unit = request.UnitId == null ? request.UnitName : request.Unit != null && request.Unit.PropertyId == request.PropertyId &&
                    (request.Unit.OrganizationId == null || request.Unit.OrganizationId == organizationId) ? request.Unit.Name : null
            }).SingleOrDefaultAsync(cancellationToken);
        if (request == null) return null;
        return (SafeMaintenanceLabel(request.PropertyName, true) ?? SafeMaintenanceLabel(request.Address, true),
            SafeMaintenanceLabel(request.Unit));
    }

    private async Task<MaintenanceContext> ReadMaintenanceContextAsync(long organizationId, long userId, long? propertyId,
        string question, IReadOnlyList<string?> sensitiveValues, CancellationToken cancellationToken,
        bool openOnly = false, long? requestId = null, bool unassignedOnly = false)
    {
        var visible = VisibleMaintenance(organizationId, userId, propertyId);
        if (requestId.HasValue) visible = visible.Where(request => request.Id == requestId.Value);
        var urgentOnly = !requestId.HasValue && UrgentMaintenanceRead.IsMatch(question);
        if (openOnly || urgentOnly)
            visible = visible.Where(request => request.Status != EMaintenanceStatus.Resolved && request.Status != EMaintenanceStatus.Cancelled);
        if (unassignedOnly)
            visible = visible.Where(request => request.AssignedToType == EAssignedToType.Unassigned &&
                request.Status != EMaintenanceStatus.Assigned && request.Status != EMaintenanceStatus.Scheduled &&
                request.Status != EMaintenanceStatus.InProgress);
        if (urgentOnly)
            visible = visible.Where(request => request.Urgency == MaintenanceUrgency.Emergency ||
                request.Urgency == MaintenanceUrgency.Urgent || request.Priority == EMaintenancePriority.High);
        var total = await visible.CountAsync(cancellationToken);
        if (total == 0)
            return new(new { Requests = Array.Empty<object>() }, [], new([], []));
        var requests = await visible
            .OrderBy(request => request.Status == EMaintenanceStatus.Resolved || request.Status == EMaintenanceStatus.Cancelled)
            .ThenByDescending(request => request.Urgency).ThenByDescending(request => request.Priority)
            .ThenByDescending(request => request.UpdatedAt).ThenByDescending(request => request.Id)
            .Take(MaxMaintenanceRecords)
            .Select(request => new
            {
                request.Id, request.Title, request.Description, request.LandlordSummary, request.LocationDetails,
                request.Status, request.Priority, request.Urgency, request.CreatedAt, request.UpdatedAt, request.TriagedAtUtc,
                request.AcknowledgeByUtc, request.ActionByUtc, request.ScheduledDate, request.CompletedAt,
                request.AssignedToType, request.AssignedAt, request.EstimateRequired, request.StopTroubleshooting,
                PhotoCount = request.Images.Count,
                Attachments = request.Attachments.Where(item => item.LifecycleState == MaintenanceAttachmentLifecycleState.Active)
                    .OrderByDescending(item => item.Id).Take(4).Select(item => new { item.Purpose, item.MediaType, item.CreatedAtUtc }).ToList(),
                PreferredWindows = request.PreferredWindows.Where(item => item.Status == MaintenancePreferredWindowStatus.Active)
                    .OrderBy(item => item.StartsAtUtc).ThenBy(item => item.Id).Take(3).Select(item => new { item.StartsAtUtc, item.EndsAtUtc }).ToList(),
                Troubleshooting = request.TroubleshootingSteps.OrderByDescending(item => item.Id).Take(3)
                    .Select(item => new { item.Instruction, item.Outcome, item.TenantResponse, item.AttemptedAtUtc }).ToList(),
                Estimates = request.Estimates.OrderByDescending(item => item.Id).Take(3)
                    .Select(item => new { item.Status, item.Amount, item.Currency, item.Scope, item.ValidUntilUtc, item.DecisionReason }).ToList(),
                WorkOrders = request.WorkOrders.OrderByDescending(item => item.Id).Take(3)
                    .Select(item => new { item.Status, item.Scope, item.AuthorizedAmount, item.DueAtUtc, item.CancellationReason }).ToList(),
                Appointments = request.Appointments.OrderByDescending(item => item.Id).Take(3)
                    .Select(item => new { item.Status, item.StartsAtUtc, item.EndsAtUtc, item.Notes, item.CancellationReason }).ToList(),
                Completions = request.Completions.OrderByDescending(item => item.Id).Take(3)
                    .Select(item => new { item.Status, item.ResolutionNotes, item.CompletedAtUtc, item.FinalCost, item.DecisionReason }).ToList()
            }).AsSplitQuery().ToListAsync(cancellationToken);

        var ids = requests.Select(request => request.Id).ToArray();
        var fields = await MaintenanceLabels(visible.Where(request => ids.Contains(request.Id)), organizationId)
            .ToDictionaryAsync(row => row.Id, cancellationToken);
        List<MaintenanceHistoryEntry> history = ids.Length == 0 ? [] : await VisibleMaintenanceHistory(organizationId, userId, ids)
            .OrderByDescending(entry => entry.OccurredAtUtc).ThenByDescending(entry => entry.Id).Take(144)
            .Select(entry => new MaintenanceHistoryEntry(entry.Id, entry.ContextId!.Value, entry.Kind, entry.OccurredAtUtc, entry.Summary))
            .ToListAsync(cancellationToken);
        var rawText = requests.SelectMany(request => new[] { request.Title, request.Description, request.LandlordSummary, request.LocationDetails });
        var sensitive = WrenDataBoundary.BuildBoundedSensitiveValues(sensitiveValues,
            rawText.Concat(history.Select(entry => entry.Summary)));

        string? Safe(string? value, int length = 200) => string.IsNullOrWhiteSpace(value) ? null :
            WrenDataBoundary.Redact(MaintenancePrivateText.Replace(value, "[PRIVATE]"),
                WrenRedactionProfile.TrustedContext, sensitive, maxLength: length).Text;
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var included = new List<JsonElement>();
        var includedIds = new List<long>();
        var includedHistoryIds = new List<long>();
        var remaining = MaintenanceContextBudget;
        foreach (var request in requests)
        {
            if (!fields.TryGetValue(request.Id, out var display)) continue;
            var rowLabels = new Dictionary<string, string>(StringComparer.Ordinal);
            string? Label(string? value, bool address = false) => SafeMaintenanceLabel(value, address) is { } label
                ? AddMaintenanceLabel(label, labels.Count, rowLabels) : null;
            var requestHistory = history.Where(entry => entry.RequestId == request.Id).Take(6).ToList();
            var row = new
            {
                Property = Label(display.PropertyName, true) ?? Label(display.StreetAddress, true),
                PropertyAddress = display.StreetAddress == display.PropertyName ? null : Label(display.StreetAddress, true),
                Unit = Label(display.Unit),
                Title = Safe(request.Title), Description = Safe(request.Description, 1_200),
                LandlordSummary = Safe(request.LandlordSummary, 500), IssueLocation = Safe(request.LocationDetails),
                Status = request.Status.ToString(), Priority = request.Priority.ToString(), Urgency = request.Urgency.ToString(),
                OrderNumber = FormattableString.Invariant($"MR-{request.Id}"), request.CreatedAt, request.UpdatedAt, request.TriagedAtUtc,
                request.AcknowledgeByUtc, request.ActionByUtc, request.ScheduledDate, request.CompletedAt,
                Assignment = new { Type = request.AssignedToType.ToString(), Name = Label(display.Vendor ?? display.TeamMember ?? display.Contact), request.AssignedAt },
                request.EstimateRequired, request.StopTroubleshooting, request.PhotoCount,
                Attachments = request.Attachments.Select(item => new { Purpose = item.Purpose.ToString(), MediaType = item.MediaType.ToString(), item.CreatedAtUtc }),
                request.PreferredWindows,
                Troubleshooting = request.Troubleshooting.Select(item => new { Instruction = Safe(item.Instruction), Outcome = item.Outcome.ToString(), TenantResponse = Safe(item.TenantResponse), item.AttemptedAtUtc }),
                Estimates = request.Estimates.Select(item => new { Status = item.Status.ToString(), item.Amount, Currency = Safe(item.Currency, 12), Scope = Safe(item.Scope), item.ValidUntilUtc, DecisionReason = Safe(item.DecisionReason) }),
                WorkOrders = request.WorkOrders.Select(item => new { Status = item.Status.ToString(), Scope = Safe(item.Scope), item.AuthorizedAmount, item.DueAtUtc, CancellationReason = Safe(item.CancellationReason) }),
                Appointments = request.Appointments.Select(item => new { Status = item.Status.ToString(), item.StartsAtUtc, item.EndsAtUtc, Notes = Safe(item.Notes), CancellationReason = Safe(item.CancellationReason) }),
                Completions = request.Completions.Select(item => new { Status = item.Status.ToString(), ResolutionNotes = Safe(item.ResolutionNotes), item.CompletedAtUtc, item.FinalCost, DecisionReason = Safe(item.DecisionReason) }),
                History = requestHistory
                    .Select(entry => new { Kind = entry.Kind.ToString(), entry.OccurredAtUtc, Summary = Safe(entry.Summary) })
            };
            var payload = JsonSerializer.SerializeToElement(row, MaintenanceJson);
            remaining -= payload.GetRawText().Length;
            if (remaining < 0) break;
            included.Add(payload);
            includedIds.Add(request.Id);
            includedHistoryIds.AddRange(requestHistory.Select(entry => entry.Id));
            foreach (var (token, label) in rowLabels) labels.Add(token, label);
        }

        // This generic context is bounded for the model. Do not expose both the
        // sample size and a larger matching total: that invites the model to
        // hedge precise portfolio answers. Count questions use the canonical
        // portfolio reads, which query the complete visible set.
        return new(new { Requests = included }, labels,
            new(includedIds.ToArray(), includedHistoryIds.ToArray()));
    }

    private sealed record MaintenanceHistoryEntry(long Id, long RequestId, TimelineEntryKind Kind, DateTime OccurredAtUtc, string Summary);

    private IQueryable<ConversationTimelineEntry> VisibleMaintenanceHistory(long organizationId, long userId, long[] ids)
    {
        var visibleConversationIds = _dataContext.Conversations
            .WhereActiveParticipant(_dataContext.OrganizationMembers, _dataContext.Tenants, userId)
            .Where(conversation => conversation.OrganizationId == organizationId).Select(conversation => conversation.Id);
        var staff = _dataContext.OrganizationMembers.Where(member => member.OrganizationId == organizationId &&
            member.UserId == userId && member.IsActive && (member.Role == "Owner" || member.Role == "Manager"));
        var staffVisibilityFloors = _dataContext.ConversationParticipants.Where(participant => participant.UserId == userId &&
            !participant.IsDeleted && participant.StaffVisibilityFromSequence.HasValue);
        return _dataContext.ConversationTimelineEntries.AsNoTracking()
            .Where(entry => entry.OrganizationId == organizationId && entry.ContextKind == "maintenance" &&
                entry.ContextId.HasValue && ids.Contains(entry.ContextId.Value) && visibleConversationIds.Contains(entry.ConversationId) &&
                (entry.Visibility != TimelineVisibility.StaffOnly || staff.Any() &&
                    (!staffVisibilityFloors.Any(participant => participant.ConversationId == entry.ConversationId) ||
                     staffVisibilityFloors.Any(participant => participant.ConversationId == entry.ConversationId && entry.Sequence >= participant.StaffVisibilityFromSequence))));
    }

    private static string AddMaintenanceLabel(string value, int existingCount, Dictionary<string, string> rowLabels)
    {
        var token = $"WREN_MAINT_LABEL_{existingCount + rowLabels.Count + 1}";
        rowLabels.Add(token, value);
        return token;
    }

    private static void RestoreMaintenanceDisplayLabels(WrenChatResponseDto response, IReadOnlyDictionary<string, string> labels)
    {
        string Restore(string? value) => MaintenanceDisplayToken.Replace(value ?? string.Empty,
            match => labels.TryGetValue(match.Value, out var label) ? label : "[unavailable label]");
        response.Content = Restore(response.Content);
        if (response.FollowUpQuestion != null) response.FollowUpQuestion = Restore(response.FollowUpQuestion);
        if (response.ActivityLabel != null) response.ActivityLabel = Restore(response.ActivityLabel);
        if (response.ActivityStatus != null) response.ActivityStatus = Restore(response.ActivityStatus);
        if (response.ConversationTitle != null && MaintenanceDisplayToken.IsMatch(response.ConversationTitle))
            response.ConversationTitle = "Maintenance";
        foreach (var metric in response.Metrics ?? [])
        {
            metric.Label = Restore(metric.Label);
            metric.Value = Restore(metric.Value);
        }
        foreach (var item in response.Items ?? [])
        {
            item.Title = Restore(item.Title);
            item.Detail = Restore(item.Detail);
            if (item.Value != null) item.Value = Restore(item.Value);
        }
    }
}
