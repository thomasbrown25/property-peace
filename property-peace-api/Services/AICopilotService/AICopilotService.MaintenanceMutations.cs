using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Maintenance;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const RegexOptions MaintenanceCommandRegex = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex MaintenanceMutationIntent = new(
        @"(?:^|[.!?]\s+|\r?\n)\s*(?:(?:okay|alright|sure|thanks)[, ]+)?(?:(?:hey[, ]+)?wren[,. ]+)?(?:(?:can|could|would|will)\s+you\s+|(?:let['’]?s|let\s+us)\s+)?(?:(?:please|just|go\s+ahead\s+and)\s+)*(?<verb>assign|reassign|update|change|set|mark|resolve|close|cancel|acknowledge)\b\s*(?<body>.*)$",
        MaintenanceCommandRegex);
    private static readonly Regex MaintenanceMutationSubject = new(
        @"\b(?:maintenance|request|ticket)\b", MaintenanceCommandRegex);
    private static readonly Regex CurrentMaintenanceMutationSubject = new(
        @"^(?:(?:(?:the\s+)?status\s+(?:of|for|on)\s+)?(?:(?:this|that|it|(?:the\s+)?current|the)\s*(?:maintenance\s*)?(?:request|ticket|one)?)(?:\s*['’]s)?(?:\s+status)?|(?:the\s+)?status)$",
        MaintenanceCommandRegex);
    private static readonly Regex SpecificMaintenanceMutationSubject = new(
        @"^(?:(?:the\s+)?status\s+(?:of|for|on)\s+)?(?:(?:the|this|that|my|a)\s+)?(?:maintenance\s+)?(?:(?:request|ticket)(?:\s+REFERENCE)?|REFERENCE)(?:\s*['’]s)?(?:\s+status)?$",
        MaintenanceCommandRegex);
    private static readonly Regex MaintenanceMutationSelection = new(@"(?:^|\s+)(?:to|as)\s+(?<selection>.+)$", MaintenanceCommandRegex);
    private static readonly Regex MaintenanceStatusAtEnd = new(
        @"\b(?<status>awaiting\s+(?:tenant|approval)|in\s+progress|in-progress|reported|acknowledged|scheduled|resolved|completed|complete|closed|assigned|cancelled|canceled)$",
        MaintenanceCommandRegex);
    private static readonly Regex MaintenanceReference = new(
        @"\bMR[\s-]+(?<year>[0-9]{4})[\s-]+(?<sequence>[0-9]+)\b|\b(?:request|ticket)\s+(?:(?:number|id)\s+)?#?\s*(?<id>[0-9]+)\b|#\s*(?<bare>[0-9]+)\b",
        MaintenanceCommandRegex);
    private static readonly Regex UnrelatedNumericReference = new(@"\b(?:unit|apartment|suite|apt\.?|vendor|work order)\s*$", MaintenanceCommandRegex);
    private static readonly Regex VendorReference = new(@"^(?:vendor\s+)?(?:#|number\s+)\s*(?<id>[0-9]+)$", MaintenanceCommandRegex);
    private static readonly Regex VendorNameLead = new(@"^(?:the\s+)?vendor\s+", MaintenanceCommandRegex);
    private static readonly Regex RequestClarificationLead = new(@"^(?:it(?:\s+is|['’]s)\s+|use\s+)", MaintenanceCommandRegex);
    private static readonly Regex EstimateSelection = new(
        @"\s+(?<estimate>without (?:an? )?estimate|with (?:an? )?estimate|and require (?:an? )?estimate)$", MaintenanceCommandRegex);
    private static readonly Regex TrailingMaintenanceCourtesy = new(@"(?:\s*,?\s+(?:please|for\s+me))+$", MaintenanceCommandRegex);

    private sealed record MaintenanceMutationDraft(string ActionType, long? RequestId, EMaintenanceStatus? Status,
        long? VendorId, bool? EstimateRequired);
    private sealed record MaintenanceMutationTarget(long Id, long? OrganizationId, long PropertyId, long? UnitId, byte[] RowVersion,
        EMaintenanceStatus Status, EAssignedToType AssignedToType, bool EstimateRequired, string? OrderNumber, string Title, string? PropertyName,
        string? PropertyAddress);
    private sealed record MaintenanceVendorChoice(long Id, long PortalUserId, string Name, string? BusinessName);
    private sealed record MaintenanceMutationPayload(long RequestId, long PropertyId, long? UnitId, byte[] RowVersion,
        EMaintenanceStatus ExpectedStatus, EMaintenanceStatus? Status, long? VendorId, long? VendorPortalUserId, bool EstimateRequired);
    private sealed record MaintenanceResultReference(long Id, long PropertyId, long? UnitId);

    private static bool TryReadMaintenanceReference(string message, out long? requestId, out string? orderNumber)
    {
        requestId = null;
        orderNumber = null;
        foreach (Match match in MaintenanceReference.Matches(message))
        {
            if (match.Groups["bare"].Success && UnrelatedNumericReference.IsMatch(message[..match.Index])) continue;
            if (match.Groups["year"].Success)
            {
                var order = $"MR-{match.Groups["year"].Value}-{match.Groups["sequence"].Value.PadLeft(4, '0')}";
                if (requestId == null && (orderNumber == null || orderNumber == order))
                {
                    orderNumber = order;
                    continue;
                }
            }
            else if (long.TryParse(match.Groups["id"].Success ? match.Groups["id"].Value : match.Groups["bare"].Value, out var id) &&
                id > 0 && orderNumber == null && (requestId == null || requestId == id))
            {
                requestId = id;
                continue;
            }

            requestId = null;
            orderNumber = null;
            return true;
        }

        return requestId != null || orderNumber != null;
    }

    private static bool IsMaintenanceMutationRequest(string rawInput)
    {
        var intent = MaintenanceMutationIntent.Match(rawInput);
        if (!intent.Success) return false;
        var body = TrimMaintenanceMutationText(intent.Groups["body"].Value);
        var selection = MaintenanceMutationSelection.Match(body);
        var subject = selection.Success ? body[..selection.Index] : MaintenanceStatusAtEnd.Replace(body, "");
        subject = TrimMaintenanceMutationText(subject);
        return CurrentMaintenanceMutationSubject.IsMatch(subject) || MaintenanceMutationSubject.IsMatch(subject) ||
            TryReadMaintenanceReference(subject, out _, out _);
    }

    private async Task<WrenMaintenanceTurn> BuildMaintenanceMutationAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, long? contextMaintenanceRequestId, string rawInput,
        IReadOnlyList<string?> sensitiveValues, WrenMaintenanceDraft? previousDraft, CancellationToken cancellationToken)
    {
        static WrenMaintenanceTurn Reply(string message, WrenMaintenanceDraft? draft = null, MaintenanceAccess? access = null) =>
            new(new WrenChatResponseDto { Content = message, ConversationTitle = "Maintenance request" }, draft, Access: access);

        var intent = MaintenanceMutationIntent.Match(rawInput);
        var startsMutation = IsMaintenanceMutationRequest(rawInput);
        var verb = startsMutation ? intent.Groups["verb"].Value.ToLowerInvariant() : "";
        var isAssignment = startsMutation ? verb is "assign" or "reassign" : previousDraft?.Mutation?.ActionType == WrenActionTypes.AssignMaintenanceVendor;
        var actionType = isAssignment ? WrenActionTypes.AssignMaintenanceVendor : WrenActionTypes.UpdateMaintenanceStatus;
        if (!(await AuthorizeWrenActionAsync(actionType, organizationId, userId, cancellationToken)).IsAvailable)
            return Reply("You need maintenance management access in this workspace to make that change.");
        if (previousDraft?.Mutation != null && CancelMaintenanceDraft.IsMatch(rawInput))
            return Reply("Okay, I’ve discarded the maintenance change draft.");

        var previous = startsMutation ? null : previousDraft?.Mutation;
        var startedBy = previous == null ? userMessageId : previousDraft!.StartedByMessageId;
        var expires = previous == null ? DateTime.UtcNow.AddMinutes(30) : previousDraft!.ExpiresAtUtc;
        var body = TrimMaintenanceMutationText(startsMutation ? intent.Groups["body"].Value : rawInput);
        var selection = startsMutation ? MaintenanceMutationSelection.Match(body) : Match.Empty;
        var subject = selection.Success ? TrimMaintenanceMutationText(body[..selection.Index]) : body;
        var value = selection.Success ? selection.Groups["selection"].Value : "";
        if (!startsMutation && previousDraft?.Awaiting == "request")
            subject = RequestClarificationLead.Replace(subject, "");
        var hasExplicitRequest = TryReadMaintenanceReference(subject, out var explicitId, out var orderNumber);
        if (!startsMutation && previousDraft?.Awaiting == "request" && !hasExplicitRequest && long.TryParse(subject, out var statedId) && statedId > 0)
        {
            hasExplicitRequest = true;
            explicitId = statedId;
        }

        EMaintenanceStatus? newStatus = previous?.Status;
        if (!isAssignment)
        {
            newStatus = verb switch
            {
                "resolve" or "close" => EMaintenanceStatus.Resolved,
                "cancel" => EMaintenanceStatus.Cancelled,
                "acknowledge" => EMaintenanceStatus.Acknowledged,
                _ => newStatus
            };
            if (selection.Success || !startsMutation && previousDraft?.Awaiting == "status")
            {
                newStatus = ReadUserMaintenanceStatus(selection.Success ? value : body);
            }
            else if (startsMutation && MaintenanceStatusAtEnd.Match(body) is { Success: true, Index: > 0 } statusMatch)
            {
                newStatus = ReadUserMaintenanceStatus(statusMatch.Value);
                subject = TrimMaintenanceMutationText(body[..statusMatch.Index]);
            }
        }

        if (startsMutation && !CurrentMaintenanceMutationSubject.IsMatch(subject) && !IsSpecificMaintenanceMutationSubject(subject))
            return Reply("I can change the status of a maintenance request or assign it to a vendor. Ask for one change and give me the maintenance request number.");
        if (!startsMutation && previousDraft?.Awaiting == "request" && hasExplicitRequest &&
            !IsSpecificMaintenanceMutationSubject(subject) && !long.TryParse(subject, out _))
        {
            explicitId = null;
            orderNumber = null;
        }

        var requestedId = hasExplicitRequest ? explicitId : previous?.RequestId;
        if (!hasExplicitRequest && requestedId == null && (CurrentMaintenanceMutationSubject.IsMatch(subject) ||
            !startsMutation && previousDraft?.Awaiting != "request"))
            requestedId = contextMaintenanceRequestId;
        var target = await FindMaintenanceMutationTargetAsync(organizationId, userId, conversation.PropertyId,
            requestedId, orderNumber, cancellationToken);

        var estimateRequired = previous?.EstimateRequired;
        MaintenanceVendorChoice? vendor = null;
        string? vendorIssue = null;
        if (isAssignment)
        {
            var desiredVendor = startsMutation ? value : previousDraft?.Awaiting == "vendor" ? body : "";
            var estimate = EstimateSelection.Match(desiredVendor);
            if (estimate.Success)
            {
                estimateRequired = !estimate.Groups["estimate"].Value.StartsWith("without", StringComparison.OrdinalIgnoreCase);
                desiredVendor = desiredVendor[..estimate.Index];
            }
            (vendor, vendorIssue) = await FindMaintenanceVendorAsync(organizationId, previous?.VendorId,
                TrimMaintenanceMutationText(desiredVendor), cancellationToken);
        }

        WrenMaintenanceDraft Clarify(string awaiting) => new(null, null, false, null, awaiting, expires, startedBy,
            new MaintenanceMutationDraft(actionType, target?.Id, newStatus, vendor?.Id, estimateRequired));

        if (target is null)
            return Reply(hasExplicitRequest || requestedId.HasValue
                ? "I couldn’t match that request in this workspace. Which maintenance request number should I use?"
                : "Which maintenance request should I change? Tell me the request number or open the request and ask again.", Clarify("request"));

        var access = new MaintenanceAccess([target.Id], []);
        if (isAssignment && target.OrganizationId == null)
            return Reply("This request needs to belong to the workspace before a vendor can be assigned.", access: access);
        if (!isAssignment && newStatus == null)
            return Reply("What status should I set? For example, say In progress, Scheduled, or Resolved.", Clarify("status"));
        if (isAssignment && vendor == null)
            return Reply(vendorIssue ?? "Which vendor should I assign? Tell me the vendor’s name.", Clarify("vendor"));
        if (isAssignment && target.Status is EMaintenanceStatus.Resolved or EMaintenanceStatus.Cancelled)
            return Reply($"This request is {MaintenanceStatusLabel(target.Status).ToLowerInvariant()} and can’t be assigned in its current status.", access: access);
        if (!isAssignment && newStatus == target.Status)
            return Reply($"This request is already marked {MaintenanceStatusLabel(target.Status).ToLowerInvariant()}.", access: access);
        if (!isAssignment && newStatus == EMaintenanceStatus.Assigned && target.AssignedToType == EAssignedToType.Unassigned)
            return Reply("This request needs an assignee first. Tell me which vendor you’d like to assign to it.", access: access);
        if (target.RowVersion.Length == 0)
            return Reply("I couldn’t verify the current version of this request. Reopen the request and ask me again.");

        var propertyLabel = SafeMaintenanceLabel(target.PropertyName, true) ?? SafeMaintenanceLabel(target.PropertyAddress, true) ?? "Selected property";
        var vendorLabel = SafeMaintenanceLabel(vendor?.BusinessName) ?? SafeMaintenanceLabel(vendor?.Name) ?? "Selected vendor";
        var requestTitle = SafeMaintenanceLabel(WrenDataBoundary.Redact(target.Title, WrenRedactionProfile.GeneratedOutput, sensitiveValues).Text);
        var requestLabel = SafeMaintenanceLabel(target.OrderNumber) ?? $"Request #{target.Id}";
        var label = isAssignment ? "Assign maintenance vendor" : "Update maintenance status";
        var requireEstimate = estimateRequired ?? target.EstimateRequired;
        var resultStatus = MaintenanceStatusLabel(isAssignment
            ? requireEstimate ? EMaintenanceStatus.AwaitingApproval : EMaintenanceStatus.Assigned
            : newStatus!.Value);
        var currentStatus = MaintenanceStatusLabel(target.Status);
        var spokenTarget = requestTitle == null ? $"the maintenance request at {propertyLabel}" : $"‘{requestTitle}’ at {propertyLabel}";
        var items = new List<WrenResultItemDto>
        {
            new() { Title = "Request", Detail = requestTitle == null ? requestLabel : $"{requestLabel} · {requestTitle}" },
            new() { Title = "Property", Detail = propertyLabel },
            new() { Title = "Current status", Detail = currentStatus }
        };
        if (isAssignment)
        {
            items.Add(new() { Title = "Vendor", Detail = vendorLabel });
            items.Add(new() { Title = "Estimate required", Detail = requireEstimate ? "Yes" : "No" });
        }
        items.Add(new() { Title = "New status", Detail = resultStatus });
        var payload = new MaintenanceMutationPayload(target.Id, target.PropertyId, target.UnitId, target.RowVersion, target.Status,
            newStatus, vendor?.Id, vendor?.PortalUserId, requireEstimate);
        var confirmation = new WrenActionConfirmation
        {
            OrganizationId = organizationId, UserId = userId, ConversationId = conversation.Id, RequestedByMessageId = startedBy,
            ActionType = actionType, FriendlyLabel = label, ActionPayloadJson = JsonSerializer.Serialize(payload, MaintenanceConfirmationJson),
            ExpiresAt = DateTime.UtcNow.AddMinutes(30)
        };
        return new WrenMaintenanceTurn(new WrenChatResponseDto
        {
            Content = isAssignment
                ? $"Assign {spokenTarget} to {vendorLabel} and set its status to {resultStatus}?"
                : $"Change {spokenTarget} from {currentStatus} to {resultStatus}?",
            ConversationTitle = "Maintenance request", Items = items
        }, Confirmation: confirmation, DisplayValues: [propertyLabel, vendorLabel], Access: access);
    }

    private static bool IsSpecificMaintenanceMutationSubject(string subject) =>
        SpecificMaintenanceMutationSubject.IsMatch(MaintenanceReference.Replace(subject, "REFERENCE"));

    private async Task<MaintenanceMutationTarget?> FindMaintenanceMutationTargetAsync(long organizationId, long userId, long? propertyId,
        long? requestId, string? orderNumber, CancellationToken cancellationToken)
    {
        if (requestId is not > 0 && orderNumber == null) return null;
        var visible = MutableMaintenance(organizationId, userId, propertyId);
        var matching = requestId is > 0 ? visible.Where(request => request.Id == requestId) : visible.Where(request => request.OrderNumber == orderNumber);
        var targets = await matching.Select(request => new MaintenanceMutationTarget(request.Id, request.OrganizationId, request.PropertyId, request.UnitId,
                request.RowVersion, request.Status, request.AssignedToType, request.EstimateRequired, request.OrderNumber, request.Title, request.Property.Name,
                request.Property.StreetAddress)).Take(2).ToListAsync(cancellationToken);
        return targets.Count == 1 ? targets[0] : null;
    }

    private IQueryable<MaintenanceRequest> MutableMaintenance(long organizationId, long userId, long? propertyId) =>
        VisibleMaintenance(organizationId, userId, propertyId).Where(request => request.UnitId == null || request.Unit != null &&
            request.Unit.PropertyId == request.PropertyId && (request.Unit.OrganizationId == null || request.Unit.OrganizationId == organizationId));

    private async Task<(MaintenanceVendorChoice? Vendor, string? Issue)> FindMaintenanceVendorAsync(long organizationId,
        long? previousVendorId, string vendorSelection, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(vendorSelection) && previousVendorId == null) return (null, null);
        var eligible = _dataContext.Vendors.AsNoTracking().Where(vendor => vendor.OrganizationId == organizationId && vendor.IsActive &&
            !vendor.IsDeleted && vendor.PortalUserId > 0);
        var vendorReference = VendorReference.Match(vendorSelection);
        if (vendorReference.Success && long.TryParse(vendorReference.Groups["id"].Value, out var vendorId))
            eligible = eligible.Where(vendor => vendor.Id == vendorId);
        else if (!string.IsNullOrEmpty(vendorSelection))
        {
            var name = VendorNameLead.Replace(vendorSelection, "").ToUpperInvariant();
            eligible = eligible.Where(vendor => vendor.Name.Trim().ToUpper() == name || vendor.BusinessName != null && vendor.BusinessName.Trim().ToUpper() == name);
        }
        else
            eligible = eligible.Where(vendor => vendor.Id == previousVendorId);
        var matches = await eligible.Select(vendor => new MaintenanceVendorChoice(vendor.Id, vendor.PortalUserId!.Value,
            vendor.Name, vendor.BusinessName)).Take(2).ToListAsync(cancellationToken);
        return matches.Count switch
        {
            0 => (null, "I couldn’t find an active vendor with that name and a linked portal account in this workspace. What vendor should I use?"),
            1 => (matches[0], null),
            _ => (null, "More than one active vendor has that name. What’s the exact business name or vendor number?")
        };
    }

    private static string TrimMaintenanceMutationText(string value) =>
        TrailingMaintenanceCourtesy.Replace(value.Trim(' ', '\t', '\r', '\n', '.', ',', '!', '?'), "").TrimEnd(' ', ',');

    private static EMaintenanceStatus? ReadUserMaintenanceStatus(string value) => NormalizeForMatch(value) switch
    {
        "reported" => EMaintenanceStatus.Reported,
        "acknowledged" => EMaintenanceStatus.Acknowledged,
        "scheduled" => EMaintenanceStatus.Scheduled,
        "inprogress" => EMaintenanceStatus.InProgress,
        "resolved" or "completed" or "complete" or "closed" => EMaintenanceStatus.Resolved,
        "awaitingtenant" => EMaintenanceStatus.AwaitingTenant,
        "awaitingapproval" => EMaintenanceStatus.AwaitingApproval,
        "assigned" => EMaintenanceStatus.Assigned,
        "cancelled" or "canceled" => EMaintenanceStatus.Cancelled,
        _ => null
    };

    private static string MaintenanceStatusLabel(EMaintenanceStatus status) => status switch
    {
        EMaintenanceStatus.InProgress => "In progress",
        EMaintenanceStatus.AwaitingTenant => "Awaiting tenant",
        EMaintenanceStatus.AwaitingApproval => "Awaiting approval",
        _ => status.ToString()
    };

    private static MaintenanceMutationPayload? ReadMaintenanceMutationPayload(WrenActionConfirmation confirmation)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<MaintenanceMutationPayload>(confirmation.ActionPayloadJson, MaintenanceConfirmationJson);
            if (payload is not { RequestId: > 0, PropertyId: > 0, UnitId: not <= 0, RowVersion: { Length: > 0 } } || !Enum.IsDefined(payload.ExpectedStatus))
                return null;
            return confirmation.ActionType switch
            {
                WrenActionTypes.UpdateMaintenanceStatus when payload.Status is { } status && Enum.IsDefined(status) &&
                    payload.VendorId is null && payload.VendorPortalUserId is null => payload,
                WrenActionTypes.AssignMaintenanceVendor when payload.Status is null && payload.VendorId > 0 && payload.VendorPortalUserId > 0 => payload,
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<MaintenanceApiResult<MaintenanceResultReference>> ExecuteMaintenanceMutationAsync(WrenActionConfirmation snapshot,
        CancellationToken cancellationToken)
    {
        var current = await ClaimMaintenanceConfirmationAsync(snapshot, cancellationToken);
        var payload = ReadMaintenanceMutationPayload(current);
        if (payload is null)
            throw new MaintenanceConfirmationRejection("failed", "invalid_payload",
                "This maintenance draft could not be used. Ask Wren to prepare a new draft.");

        var conversationHasScope = await _dataContext.WrenConversations.AsNoTracking().AnyAsync(conversation =>
            conversation.Id == current.ConversationId && conversation.OrganizationId == current.OrganizationId && conversation.UserId == current.UserId &&
            !conversation.IsArchived && (conversation.PropertyId == null || conversation.PropertyId == payload.PropertyId), cancellationToken);
        // Keep the authorized row tracked so the existing workflow uses this version in its write.
        var scopedRequest = conversationHasScope ? await MutableMaintenance(current.OrganizationId, current.UserId, payload.PropertyId)
            .AsTracking().SingleOrDefaultAsync(request => request.Id == payload.RequestId && request.UnitId == payload.UnitId, cancellationToken) : null;
        if (scopedRequest is null)
            throw new MaintenanceConfirmationRejection("denied", "invalid_scope",
                "This maintenance request is no longer available in the chat’s scope.");
        if (scopedRequest.Status != payload.ExpectedStatus || !scopedRequest.RowVersion.SequenceEqual(payload.RowVersion))
            throw MaintenanceMutationChanged();

        try
        {
            if (current.ActionType == WrenActionTypes.UpdateMaintenanceStatus)
            {
                var result = await _maintenanceApi!.ChangeStatusAsync(payload.RequestId, new(payload.Status!.Value, payload.ExpectedStatus), cancellationToken);
                RequireMaintenanceMutationSuccess(result.Code, result.ErrorCode);
                if (result.Value is not { } changed || changed.Id != payload.RequestId || changed.Status != payload.Status)
                    throw new InvalidOperationException("The status change did not match its maintenance draft.");
            }
            else
            {
                if (scopedRequest.OrganizationId == null)
                    throw new MaintenanceConfirmationRejection("denied", "invalid_scope", "The request needs to belong to the workspace before assigning a vendor.");
                var result = await _maintenanceApi!.AssignAsync(payload.RequestId,
                    new(EAssignedToType.Vendor, payload.VendorPortalUserId, payload.VendorId, payload.EstimateRequired), cancellationToken);
                RequireMaintenanceMutationSuccess(result.Code, result.ErrorCode);
                if (result.Value is not { AssignedToType: EAssignedToType.Vendor } assignment || assignment.VendorId != payload.VendorId ||
                    assignment.AssignedToUserId != payload.VendorPortalUserId || assignment.AssignedByUserId != current.UserId ||
                    assignment.EstimateRequired != payload.EstimateRequired)
                    throw new InvalidOperationException("The vendor assignment did not match its maintenance draft.");
            }

            var stillInScope = await MutableMaintenance(current.OrganizationId, current.UserId, payload.PropertyId)
                .AnyAsync(request => request.Id == payload.RequestId && request.UnitId == payload.UnitId, cancellationToken);
            if (!stillInScope || !(await AuthorizeWrenActionAsync(current.ActionType, current.OrganizationId, current.UserId, cancellationToken)).IsAvailable)
                throw new MaintenanceConfirmationRejection("denied", "invalid_scope", "The request is no longer available for this change.");

            FinalizeMaintenanceConfirmation(current, "completed", "completed",
                current.ActionType == WrenActionTypes.UpdateMaintenanceStatus ? "Maintenance status updated." : "Maintenance vendor assigned.");
            return MaintenanceApiResult<MaintenanceResultReference>.Success(new(payload.RequestId, payload.PropertyId, payload.UnitId));
        }
        catch (DbUpdateConcurrencyException)
        {
            throw MaintenanceMutationChanged();
        }
    }

    private static MaintenanceConfirmationRejection MaintenanceMutationChanged() => new("failed", "version_conflict",
        "This request changed after the draft was prepared. Review the current request and ask Wren to prepare the change again.");

    private static void RequireMaintenanceMutationSuccess(MaintenanceApiResultCode code, string? errorCode)
    {
        if (code == MaintenanceApiResultCode.Success) return;
        throw errorCode switch
        {
            "maintenance.status_conflict" or "maintenance.version_conflict" => MaintenanceMutationChanged(),
            "maintenance.assignment_invalid_state" => new MaintenanceConfirmationRejection("failed", "invalid_state", "This request can’t be assigned in its current status."),
            "maintenance.assignment_active_work_order" => new MaintenanceConfirmationRejection("failed", "active_work_order", "This request has an active work order. Review it before changing the assignment."),
            "maintenance.vendor_not_ready" => new MaintenanceConfirmationRejection("failed", "vendor_not_ready", "The selected vendor is no longer available for assignment in this workspace."),
            _ => new MaintenanceConfirmationRejection("failed", "mutation_failed", "The maintenance change could not be applied. Review the request and ask Wren to prepare it again.")
        };
    }
}
