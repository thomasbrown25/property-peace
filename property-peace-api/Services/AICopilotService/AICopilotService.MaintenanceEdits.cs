using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private static readonly Regex MaintenanceDeleteIntent = new(
        @"^\s*(?:(?:can|could|would|will)\s+you\s+)?(?:please\s+)?(?:delete|remove)\b\s+(?:the\s+)?(?:maintenance\s+)?(?:request|ticket)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MaintenanceEditIntent = new(
        @"^\s*(?:(?:can|could|would|will)\s+you\s+)?(?:please\s+)?(?:edit|update|change)\b\s+(?:the\s+)?(?<field>title|description|priority)\b.*?\b(?:to|as)\s+(?<value>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex CurrentMaintenanceEditSubject = new(
        @"\b(?:this|that|current|selected)\s+(?:maintenance\s+)?(?:request|ticket)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private sealed record MaintenanceEditPayload(long RequestId, long PropertyId, long? UnitId, byte[] RowVersion,
        string Kind, string? Title, string? Description, EMaintenancePriority? Priority);

    internal static bool IsMaintenanceEditRequest(string rawInput) =>
        MaintenanceDeleteIntent.IsMatch(rawInput) || MaintenanceEditIntent.IsMatch(rawInput);

    private async Task<WrenMaintenanceTurn?> TryBuildMaintenanceEditAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, long? contextMaintenanceRequestId, string rawInput,
        IReadOnlyList<string?> sensitiveValues, CancellationToken cancellationToken)
    {
        var delete = MaintenanceDeleteIntent.IsMatch(rawInput);
        var edit = MaintenanceEditIntent.Match(rawInput);
        if (!delete && !edit.Success) return null;

        // A command must name a maintenance record (or use an existing record context). Do not
        // infer a maintenance target from a bare number in an unrelated command.
        if (Regex.Matches(rawInput, @"[.!?]\s+(?:delete|remove|edit|update|change)\b", RegexOptions.IgnoreCase).Count > 0 ||
            Regex.IsMatch(rawInput, @"\b(?:lease|payment|invoice|tenant|property)\s*(?:number|id)?\s*#?\s*\d+", RegexOptions.IgnoreCase))
            return new WrenMaintenanceTurn(new WrenChatResponseDto { Content = "I can make one maintenance change at a time. Name the maintenance request and the change you want." });

        var actionType = delete ? WrenActionTypes.DeleteMaintenanceRequest : WrenActionTypes.EditMaintenanceRequest;
        if (!(await AuthorizeWrenActionAsync(actionType, organizationId, userId, cancellationToken)).IsAvailable)
            return new WrenMaintenanceTurn(new WrenChatResponseDto { Content = "You need maintenance management access in this workspace to make that change." });

        var referenced = TryReadMaintenanceReference(rawInput, out var requestId, out var orderNumber);
        var hasMaintenanceSubject = MaintenanceMutationSubject.IsMatch(rawInput) || CurrentMaintenanceEditSubject.IsMatch(rawInput) ||
            rawInput.Contains("MR-", StringComparison.OrdinalIgnoreCase);
        if (!referenced && !hasMaintenanceSubject)
            return new WrenMaintenanceTurn(new WrenChatResponseDto { Content = "Tell me which maintenance request to change, or open the request and ask again." });
        if (!referenced) requestId = contextMaintenanceRequestId;
        var target = await FindMaintenanceMutationTargetAsync(organizationId, userId, conversation.PropertyId,
            requestId, orderNumber, cancellationToken);
        if (target is null)
        {
            var message = referenced
                ? "I couldn’t match that maintenance request in this workspace. Check the request number and try again."
                : "Which maintenance request should I change? Tell me the request number or open the request and ask again.";
            return new WrenMaintenanceTurn(new WrenChatResponseDto { Content = message });
        }

        string? title = null;
        string? description = null;
        EMaintenancePriority? priority = null;
        if (!delete)
        {
            var value = TrimMaintenanceMutationText(edit.Groups["value"].Value);
            // Omit the request reference when it trails the command. Values must stand alone.
            value = MaintenanceReference.Replace(value, "").Trim(' ', ',', '.', ':');
            var field = edit.Groups["field"].Value.ToLowerInvariant();
            switch (field)
            {
                case "title" when value.Length is > 0 and <= 250:
                    title = value;
                    break;
                case "description" when value.Length is > 0 and <= 4000:
                    description = value;
                    break;
                case "priority":
                    priority = value.ToLowerInvariant() switch
                    {
                        "low" => EMaintenancePriority.Low,
                        "medium" or "normal" => EMaintenancePriority.Medium,
                        "high" or "urgent" => EMaintenancePriority.High,
                        _ => null
                    };
                    break;
            }
            if (title == null && description == null && priority == null)
                return new WrenMaintenanceTurn(new WrenChatResponseDto { Content = "Give me a title or description, or use Low, Medium, or High for priority." });
        }

        var requestLabel = SafeMaintenanceLabel(target.OrderNumber) ?? $"Request #{target.Id}";
        var propertyLabel = SafeMaintenanceLabel(target.PropertyName, true) ?? SafeMaintenanceLabel(target.PropertyAddress, true) ?? "Selected property";
        var requestName = SafeMaintenanceLabel(target.Title) ?? requestLabel;
        if (delete && await ReadMaintenanceDeletionBlockerAsync(target.Id, target.Status, cancellationToken) is { } blocker)
            return new WrenMaintenanceTurn(new WrenChatResponseDto { Content = blocker }, Access: new MaintenanceAccess([target.Id], []));
        var items = new List<WrenResultItemDto>
        {
            new() { Title = "Request", Detail = requestLabel },
            new() { Title = "Property", Detail = propertyLabel }
        };
        if (delete) items.Add(new() { Title = "Effect", Detail = "The request will be removed from normal lists while its history is retained." });
        else if (title != null) items.Add(new() { Title = "New title", Detail = title });
        else if (description != null) items.Add(new() { Title = "New description", Detail = description });
        else items.Add(new() { Title = "New priority", Detail = priority!.Value.ToString() });

        var payload = new MaintenanceEditPayload(target.Id, target.PropertyId, target.UnitId, target.RowVersion,
            delete ? "delete" : "edit", title, description, priority);
        var confirmation = new WrenActionConfirmation
        {
            OrganizationId = organizationId,
            UserId = userId,
            ConversationId = conversation.Id,
            RequestedByMessageId = userMessageId,
            ActionType = actionType,
            FriendlyLabel = delete ? "Delete maintenance request" : "Edit maintenance request",
            ActionPayloadJson = JsonSerializer.Serialize(payload, MaintenanceConfirmationJson),
            ExpiresAt = DateTime.UtcNow.AddMinutes(30)
        };
        return new WrenMaintenanceTurn(new WrenChatResponseDto
        {
            Content = delete
                ? $"Remove ‘{requestName}’ at {propertyLabel} from the maintenance list? Its history will be retained."
                : title != null
                    ? $"Rename ‘{requestName}’ at {propertyLabel} to {SafeMaintenanceLabel(title) ?? "the title you provided"}?"
                    : description != null
                        ? $"Replace the description of ‘{requestName}’ at {propertyLabel} with the one you provided?"
                        : $"Change the priority of ‘{requestName}’ at {propertyLabel} to {priority}?",
            ConversationTitle = "Maintenance request",
            Items = items
        }, Confirmation: confirmation, DisplayValues: [propertyLabel], Access: new MaintenanceAccess([target.Id], []));
    }

    private static string? MaintenanceEditConfirmationOperation(string actionType) => actionType switch
    {
        WrenActionTypes.EditMaintenanceRequest => "wren.request.edit",
        WrenActionTypes.DeleteMaintenanceRequest => "wren.request.delete",
        _ => null
    };

    private static MaintenanceEditPayload? ReadMaintenanceEditPayload(WrenActionConfirmation confirmation)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<MaintenanceEditPayload>(confirmation.ActionPayloadJson, MaintenanceConfirmationJson);
            if (payload is not { RequestId: > 0, PropertyId: > 0, RowVersion: { Length: > 0 } } ||
                payload.UnitId is <= 0 || payload.Kind is not ("edit" or "delete")) return null;
            if (payload.Kind == "delete")
                return confirmation.ActionType == WrenActionTypes.DeleteMaintenanceRequest ? payload : null;
            var oneField = new[] { payload.Title, payload.Description, payload.Priority?.ToString() }.Count(value => value != null) == 1;
            return confirmation.ActionType == WrenActionTypes.EditMaintenanceRequest && oneField ? payload : null;
        }
        catch (JsonException) { return null; }
    }

    private async Task<MaintenanceApiResult<MaintenanceResultReference>> ExecuteMaintenanceEditAsync(
        WrenActionConfirmation snapshot, CancellationToken cancellationToken)
    {
        var current = await ClaimMaintenanceConfirmationAsync(snapshot, cancellationToken);
        var payload = ReadMaintenanceEditPayload(current);
        if (payload is null)
            throw new MaintenanceConfirmationRejection("failed", "invalid_payload", "This maintenance draft could not be used. Ask Wren to prepare a new draft.");

        var request = await _dataContext.MaintenanceRequests.IgnoreQueryFilters().SingleOrDefaultAsync(item =>
            item.Id == payload.RequestId && item.PropertyId == payload.PropertyId && item.UnitId == payload.UnitId &&
            item.DeletedAtUtc == null && (item.OrganizationId == current.OrganizationId || item.OrganizationId == null), cancellationToken);
        if (request is null || !request.RowVersion.SequenceEqual(payload.RowVersion)) throw MaintenanceMutationChanged();
        var conversationHasScope = await _dataContext.WrenConversations.AsNoTracking().AnyAsync(conversation =>
            conversation.Id == current.ConversationId && conversation.OrganizationId == current.OrganizationId &&
            conversation.UserId == current.UserId && !conversation.IsArchived &&
            (conversation.PropertyId == null || conversation.PropertyId == payload.PropertyId), cancellationToken);
        if (!conversationHasScope)
            throw new MaintenanceConfirmationRejection("denied", "invalid_scope", "This maintenance request is no longer available in the chat’s scope.");
        var stillVisible = await MutableMaintenance(current.OrganizationId, current.UserId, payload.PropertyId)
            .AnyAsync(item => item.Id == payload.RequestId && item.UnitId == payload.UnitId, cancellationToken);
        if (!stillVisible) throw new MaintenanceConfirmationRejection("denied", "invalid_scope", "This maintenance request is no longer available in the chat’s scope.");

        if (payload.Kind == "delete" && await ReadMaintenanceDeletionBlockerAsync(request.Id, request.Status, cancellationToken) is { } blocker)
            throw new MaintenanceConfirmationRejection("failed", "active_workflow", blocker);

        var now = DateTime.UtcNow;
        if (payload.Kind == "delete")
        {
            request.DeletedAtUtc = now;
            request.DeletedByUserId = current.UserId;
        }
        else
        {
            if (payload.Title != null) request.Title = payload.Title;
            if (payload.Description != null) request.Description = payload.Description;
            if (payload.Priority is { } priority) request.Priority = priority;
            request.UpdatedAt = now;
        }
        FinalizeMaintenanceConfirmation(current, "completed", "completed",
            payload.Kind == "delete" ? "Maintenance request removed." : "Maintenance request updated.");
        await _dataContext.SaveChangesAsync(cancellationToken);
        return MaintenanceApiResult<MaintenanceResultReference>.Success(new(payload.RequestId, payload.PropertyId, payload.UnitId));
    }

    private async Task<string?> ReadMaintenanceDeletionBlockerAsync(long requestId, EMaintenanceStatus status,
        CancellationToken cancellationToken)
    {
        if (status is not (EMaintenanceStatus.Reported or EMaintenanceStatus.Resolved or EMaintenanceStatus.Cancelled))
            return "This maintenance request is active. Resolve or cancel it before removing it from normal lists.";

        var activeWorkOrder = await _dataContext.MaintenanceWorkOrders.AsNoTracking().AnyAsync(order =>
            order.MaintenanceRequestId == requestId && new[]
            {
                MaintenanceWorkOrderStatus.Issued, MaintenanceWorkOrderStatus.Accepted, MaintenanceWorkOrderStatus.InProgress
            }.Contains(order.Status), cancellationToken);
        if (activeWorkOrder) return "This maintenance request has an active work order. Close or cancel the work order before removing the request.";

        var pendingAppointment = await _dataContext.MaintenanceAppointments.AsNoTracking().AnyAsync(appointment =>
            appointment.MaintenanceRequestId == requestId && new[]
            {
                MaintenanceAppointmentStatus.Proposed, MaintenanceAppointmentStatus.Confirmed, MaintenanceAppointmentStatus.InProgress
            }.Contains(appointment.Status), cancellationToken);
        if (pendingAppointment) return "This maintenance request has a pending appointment. Complete or cancel the appointment before removing the request.";

        var pendingEstimate = await _dataContext.MaintenanceEstimates.AsNoTracking().AnyAsync(estimate =>
            estimate.MaintenanceRequestId == requestId && new[]
            {
                MaintenanceEstimateStatus.Draft, MaintenanceEstimateStatus.Submitted, MaintenanceEstimateStatus.Approved
            }.Contains(estimate.Status), cancellationToken);
        return pendingEstimate ? "This maintenance request has an active estimate. Resolve the estimate before removing the request." : null;
    }
}
