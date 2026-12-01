using System.Text.Json;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Maintenance;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string MaintenanceCreationOperation = "wren.request.create";
    private const string MaintenanceStatusOperation = "wren.request.status.update";
    private const string MaintenanceVendorOperation = "wren.request.vendor.assign";
    private static readonly JsonSerializerOptions MaintenanceConfirmationJson = new(JsonSerializerDefaults.Web);

    private sealed class MaintenanceConfirmationRejection(string? status, string? outcome = null, string? message = null)
        : Exception(message)
    {
        public string? Status { get; } = status;
        public string? Outcome { get; } = outcome;
    }

    private static string? MaintenanceConfirmationOperation(string actionType) => actionType switch
    {
        WrenActionTypes.CreateMaintenanceRequest => MaintenanceCreationOperation,
        WrenActionTypes.UpdateMaintenanceStatus => MaintenanceStatusOperation,
        WrenActionTypes.AssignMaintenanceVendor => MaintenanceVendorOperation,
        _ => MaintenanceEditConfirmationOperation(actionType)
    };

    private Task<ServiceResponse<WrenConfirmationResultDto>> ConfirmMaintenanceActionAsync(WrenActionConfirmation snapshot,
        string operation, IEnumerable<string?> sensitiveValues, CancellationToken cancellationToken) =>
        snapshot.ActionType switch
        {
            WrenActionTypes.CreateMaintenanceRequest => ConfirmWrenMutationAsync(snapshot, operation, ExecuteMaintenanceCreationAsync, sensitiveValues, cancellationToken),
            WrenActionTypes.EditMaintenanceRequest or WrenActionTypes.DeleteMaintenanceRequest =>
                ConfirmWrenMutationAsync(snapshot, operation, ExecuteMaintenanceEditAsync, sensitiveValues, cancellationToken),
            _ => ConfirmWrenMutationAsync(snapshot, operation, ExecuteMaintenanceMutationAsync, sensitiveValues, cancellationToken)
        };

    private async Task<ServiceResponse<WrenConfirmationResultDto>> ConfirmWrenMutationAsync<T>(
        WrenActionConfirmation snapshot, string operation,
        Func<WrenActionConfirmation, CancellationToken, Task<MaintenanceApiResult<T>>> execute,
        IEnumerable<string?> sensitiveValues, CancellationToken cancellationToken)
    {
        // The command executor owns the transaction. Do not retain the pre-claim tracked entity.
        _dataContext.Entry(snapshot).State = EntityState.Detached;
        MaintenanceApiResult<T>? execution = null;
        MaintenanceConfirmationRejection? rejected = null;
        try
        {
            execution = await _maintenanceCommands!.ExecuteAsync(MaintenanceConfirmationKey(snapshot),
                operation, snapshot.ActionPayloadJson, token => execute(snapshot, token), cancellationToken);
        }
        catch (MaintenanceConfirmationRejection rejection)
        {
            // A rejected confirmation must not reserve the shared draft's receipt.
            rejected = rejection;
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException)
        {
            // The executor rolls back uncommitted work. Re-read in case the failure happened after commit.
            _logger.LogWarning("Wren confirmation could not finish; errorType={ErrorType}", exception.GetType().Name);
        }

        var current = await MaintenanceConfirmationScope(snapshot).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (current?.Status == "pending" && string.Equals(current.ActionPayloadJson, snapshot.ActionPayloadJson, StringComparison.Ordinal))
        {
            if (rejected?.Status is { } rejectedStatus)
                current = await ResolvePendingMaintenanceConfirmationAsync(current, rejectedStatus, rejected.Outcome!, rejected.Message, cancellationToken);
            else if (execution?.Code == MaintenanceApiResultCode.Success)
                current = await ResolvePendingMaintenanceConfirmationAsync(current, "completed", "already_submitted",
                    "This draft was already applied.",
                    cancellationToken);
            else if (execution?.ErrorCode == "maintenance.idempotency_payload_conflict")
                current = await ResolvePendingMaintenanceConfirmationAsync(current, "failed", "already_submitted",
                    "An earlier version of this draft was already confirmed. Ask Wren to prepare a new draft for another change.", cancellationToken);
        }
        if (current is null)
            return ServiceResponse<WrenConfirmationResultDto>.CreateError("Confirmation not found.", statusCode: 404);
        if (current.Status == "pending")
        {
            var status = execution?.Code == MaintenanceApiResultCode.Unauthorized ? 403 : 409;
            return ServiceResponse<WrenConfirmationResultDto>.CreateError("The confirmation could not finish. Review the draft and try again.",
                statusCode: status);
        }

        return ServiceResponse<WrenConfirmationResultDto>.CreateSuccess(await BuildConfirmationResultAsync(current,
            current.ResolutionMessage ?? "This request has already been resolved.", sensitiveValues, cancellationToken));
    }

    private async Task<WrenActionConfirmation> ClaimMaintenanceConfirmationAsync(WrenActionConfirmation snapshot,
        CancellationToken cancellationToken)
    {
        // A conditional write claims the pending confirmation inside the maintenance transaction.
        // Claim, maintenance change, terminal status, audit, and receipt commit together.
        var scope = MaintenanceConfirmationScope(snapshot);
        var claimed = await scope.Where(confirmation => confirmation.Status == "pending")
            .ExecuteUpdateAsync(setters => setters.SetProperty(confirmation => confirmation.Status, "executing"), cancellationToken);
        if (claimed == 0)
            throw new MaintenanceConfirmationRejection(null);

        var current = await scope.SingleAsync(cancellationToken);
        var authority = await AuthorizeWrenActionAsync(current.ActionType, current.OrganizationId, current.UserId, cancellationToken);
        if (!authority.IsAvailable || !authority.Action.ConfirmationRequired)
            throw new MaintenanceConfirmationRejection("denied", "denied",
                "You no longer have permission to make this change in this workspace.");
        if (current.ExpiresAt <= DateTime.UtcNow)
            throw new MaintenanceConfirmationRejection("expired", "expired",
                "This confirmation expired before the change was applied.");

        if (!string.Equals(current.ActionPayloadJson, snapshot.ActionPayloadJson, StringComparison.Ordinal))
            throw new MaintenanceConfirmationRejection("failed", "invalid_payload",
                "This draft could not be used. Ask Wren to prepare a new draft.");
        return current;
    }

    private async Task<MaintenanceApiResult<MaintenanceRequestDetailDto>> ExecuteMaintenanceCreationAsync(
        WrenActionConfirmation snapshot, CancellationToken cancellationToken)
    {
        var current = await ClaimMaintenanceConfirmationAsync(snapshot, cancellationToken);
        var draft = ReadConfirmedMaintenanceDraft(current.ActionPayloadJson);
        if (draft is null)
            throw new MaintenanceConfirmationRejection("failed", "invalid_payload",
                "This maintenance draft could not be used. Ask Wren to prepare a new draft.");

        var conversationHasScope = await _dataContext.WrenConversations.AsNoTracking().AnyAsync(conversation =>
            conversation.Id == current.ConversationId && conversation.OrganizationId == current.OrganizationId &&
            conversation.UserId == current.UserId && !conversation.IsArchived &&
            (conversation.PropertyId == null || conversation.PropertyId == draft.PropertyId), cancellationToken);
        var propertyHasScope = conversationHasScope && await _dataContext.Properties.AsNoTracking().AnyAsync(property =>
            property.Id == draft.PropertyId && property.OrganizationId == current.OrganizationId && !property.IsDeleted &&
            (draft.UnitId == null || property.Units.Any(unit => unit.Id == draft.UnitId &&
                (unit.OrganizationId == null || unit.OrganizationId == current.OrganizationId))), cancellationToken);
        if (!propertyHasScope)
            throw new MaintenanceConfirmationRejection("denied", "invalid_scope",
                "The draft property or unit is no longer available in this chat. Ask Wren to prepare a new draft.");

        try
        {
            var created = await _maintenanceApi!.CreateAsync(draft, cancellationToken);
            if (created.Code != MaintenanceApiResultCode.Success)
                throw new MaintenanceConfirmationRejection("failed", "create_failed",
                    "The maintenance request could not be created. Review the property and issue before trying again.");

            // Roll back if ownership or the current actor changed between scope validation and creation.
            if (created.Value is not { Id: > 0 } details || !await _dataContext.MaintenanceRequests.AsNoTracking().AnyAsync(request =>
                request.Id == details.Id && request.PropertyId == draft.PropertyId && request.UnitId == draft.UnitId &&
                request.OrganizationId == current.OrganizationId && request.Property.OrganizationId == current.OrganizationId &&
                !request.Property.IsDeleted &&
                request.SubmittedByUserId == current.UserId && (request.UnitId == null ||
                    request.Unit != null && request.Unit.PropertyId == draft.PropertyId &&
                    (request.Unit.OrganizationId == null || request.Unit.OrganizationId == current.OrganizationId)), cancellationToken))
                throw new InvalidOperationException("The created maintenance request did not match the confirmed scope.");

            FinalizeMaintenanceConfirmation(current, "completed", "completed", "Maintenance request created.");
            return created;
        }
        catch (DbUpdateConcurrencyException exception)
        {
            // The general maintenance executor can commit a conflict receipt. This claim must roll back with it.
            throw new InvalidOperationException("Maintenance confirmation lost a concurrent update.", exception);
        }
    }

    private IQueryable<WrenActionConfirmation> MaintenanceConfirmationScope(WrenActionConfirmation confirmation) =>
        _dataContext.WrenActionConfirmations.Where(current => current.Id == confirmation.Id &&
            current.OrganizationId == confirmation.OrganizationId && current.UserId == confirmation.UserId &&
            current.ActionType == confirmation.ActionType);

    private async Task<WrenActionConfirmation?> ResolvePendingMaintenanceConfirmationAsync(WrenActionConfirmation snapshot,
        string status, string outcome, string message, CancellationToken cancellationToken)
    {
        var scope = MaintenanceConfirmationScope(snapshot);
        var current = await scope.SingleOrDefaultAsync(cancellationToken);
        if (current?.Status != "pending" || !string.Equals(current.ActionPayloadJson, snapshot.ActionPayloadJson, StringComparison.Ordinal))
            return current;

        FinalizeMaintenanceConfirmation(current, status, outcome, message);
        try
        {
            await _dataContext.SaveChangesAsync(cancellationToken);
            return current;
        }
        catch (DbUpdateException)
        {
            _dataContext.ChangeTracker.Clear();
            return await scope.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        }
    }

    private void FinalizeMaintenanceConfirmation(WrenActionConfirmation confirmation, string status, string outcome, string message)
    {
        var now = DateTime.UtcNow;
        confirmation.Status = status;
        confirmation.ResolvedAt = now;
        confirmation.ResolutionMessage = message;
        _dataContext.WrenAuditRecords.Add(new WrenAuditRecord
        {
            OrganizationId = confirmation.OrganizationId,
            UserId = confirmation.UserId,
            ConversationId = confirmation.ConversationId,
            ConfirmationId = confirmation.Id,
            EventKey = $"confirmation-terminal:{confirmation.Id}",
            EventType = "confirmation_confirmed",
            Outcome = outcome,
            Detail = message,
            CreatedAt = now
        });
    }

    private static CreateMaintenanceRequestDto? ReadConfirmedMaintenanceDraft(string payload)
    {
        try
        {
            var draft = JsonSerializer.Deserialize<CreateMaintenanceRequestDto>(payload, MaintenanceConfirmationJson);
            if (draft is not { PropertyId: > 0, UnitId: not <= 0 } || string.IsNullOrWhiteSpace(draft.Description) ||
                draft.Description.Trim().Length > 4000 || draft.Location?.Trim().Length > 500 ||
                (draft.Priority.HasValue && !Enum.IsDefined(draft.Priority.Value)))
                return null;

            return new CreateMaintenanceRequestDto
            {
                PropertyId = draft.PropertyId,
                UnitId = draft.UnitId,
                Description = draft.Description,
                Title = draft.Title,
                Location = draft.Location,
                Priority = draft.Priority
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<WrenConfirmationResultDto> BuildConfirmationResultAsync(WrenActionConfirmation confirmation,
        string message, IEnumerable<string?> sensitiveValues, CancellationToken cancellationToken)
    {
        var result = ToConfirmationResult(confirmation, message, sensitiveValues);
        if (PropertyRenameResultRoute(confirmation) is { } propertyRoute)
        {
            result.ResultRoute = propertyRoute;
            return result;
        }
        var routes = await ReadMaintenanceConfirmationRoutesAsync([confirmation], confirmation.OrganizationId,
            confirmation.UserId, cancellationToken);
        result.ResultRoute = routes.GetValueOrDefault(confirmation.Id);
        return result;
    }

    private sealed record MaintenanceDraftDisplay(string Property, string Unit);

    private async Task<Dictionary<long, MaintenanceDraftDisplay>> ReadMaintenanceDraftDisplaysAsync(long organizationId, long userId,
        long? conversationPropertyId, IEnumerable<WrenActionConfirmation> confirmations, CancellationToken cancellationToken)
    {
        var drafts = confirmations.Where(confirmation => confirmation.ActionType == WrenActionTypes.CreateMaintenanceRequest)
            .Select(confirmation => new { confirmation.Id, Draft = ReadConfirmedMaintenanceDraft(confirmation.ActionPayloadJson) })
            .Where(entry => entry.Draft != null && (conversationPropertyId == null || entry.Draft.PropertyId == conversationPropertyId))
            .ToDictionary(entry => entry.Id, entry => entry.Draft!);
        if (drafts.Count == 0 || !(await AuthorizeWrenActionAsync(WrenActionTypes.ReadMaintenance, organizationId, userId,
            cancellationToken)).IsAvailable)
            return [];

        var propertyIds = drafts.Values.Select(draft => draft.PropertyId).Distinct().ToArray();
        var unitIds = drafts.Values.Select(draft => draft.UnitId).OfType<long>().Distinct().ToArray();
        var properties = await _dataContext.Properties.AsNoTracking()
            .Where(property => propertyIds.Contains(property.Id) && property.OrganizationId == organizationId && !property.IsDeleted)
            .Select(property => new
            {
                property.Id, property.Name, property.StreetAddress,
                Units = property.Units.Where(unit => unitIds.Contains(unit.Id) && (unit.OrganizationId == null || unit.OrganizationId == organizationId))
                    .Select(unit => new { unit.Id, unit.Name }).ToList()
            })
            .ToDictionaryAsync(property => property.Id, cancellationToken);

        var result = new Dictionary<long, MaintenanceDraftDisplay>();
        foreach (var (confirmationId, draft) in drafts)
        {
            if (!properties.TryGetValue(draft.PropertyId, out var property)) continue;
            var unit = property.Units.SingleOrDefault(unit => unit.Id == draft.UnitId);
            if (draft.UnitId.HasValue && unit == null) continue;
            result[confirmationId] = new(
                SafeMaintenanceLabel(property.Name, true) ?? SafeMaintenanceLabel(property.StreetAddress, true) ?? "Selected property",
                unit == null ? "Whole property" : SafeMaintenanceLabel(unit.Name) ?? "Selected unit");
        }
        return result;
    }

    private async Task<Dictionary<long, string>> ReadMaintenanceConfirmationRoutesAsync(
        IEnumerable<WrenActionConfirmation> confirmations, long organizationId, long userId, CancellationToken cancellationToken)
    {
        var completed = confirmations.Where(confirmation => confirmation.Status == "completed")
            .Select(confirmation => new
            {
                Confirmation = confirmation,
                Operation = MaintenanceConfirmationOperation(confirmation.ActionType),
                KeyHash = MaintenanceCommandExecutor.Hash(MaintenanceConfirmationKey(confirmation))
            }).Where(entry => entry.Operation != null).ToArray();
        if (completed.Length == 0 || !(await AuthorizeWrenActionAsync(WrenActionTypes.ReadMaintenance, organizationId, userId,
            cancellationToken)).IsAvailable)
            return [];

        var hashes = completed.Select(entry => entry.KeyHash).Distinct().ToArray();
        var operations = completed.Select(entry => entry.Operation!).Distinct().ToArray();
        var receipts = await _dataContext.MaintenanceCommandReceipts.AsNoTracking()
            .Where(receipt => receipt.ActorUserId == userId && operations.Contains(receipt.Operation) &&
                hashes.Contains(receipt.IdempotencyKeyHash) && receipt.CompletedAtUtc != null)
            .Select(receipt => new { receipt.Operation, receipt.IdempotencyKeyHash, receipt.ResponseJson })
            .ToDictionaryAsync(receipt => (receipt.Operation, receipt.IdempotencyKeyHash),
                receipt => ReadMaintenanceConfirmationReceipt(receipt.Operation, receipt.ResponseJson), cancellationToken);

        var matches = new Dictionary<long, MaintenanceResultReference>();
        foreach (var entry in completed)
        {
            var details = receipts.GetValueOrDefault((entry.Operation!, entry.KeyHash));
            if (details is null) continue;
            var matchesDraft = entry.Confirmation.ActionType switch
            {
                WrenActionTypes.CreateMaintenanceRequest => ReadConfirmedMaintenanceDraft(entry.Confirmation.ActionPayloadJson) is { } draft &&
                    draft.PropertyId == details.PropertyId && draft.UnitId == details.UnitId,
                WrenActionTypes.EditMaintenanceRequest => ReadMaintenanceEditPayload(entry.Confirmation) is { } edit &&
                    edit.RequestId == details.Id && edit.PropertyId == details.PropertyId && edit.UnitId == details.UnitId,
                WrenActionTypes.DeleteMaintenanceRequest => false,
                _ => ReadMaintenanceMutationPayload(entry.Confirmation) is { } mutation && mutation.RequestId == details.Id &&
                    mutation.PropertyId == details.PropertyId && mutation.UnitId == details.UnitId
            };
            if (matchesDraft)
                matches[entry.Confirmation.Id] = details;
        }
        if (matches.Count == 0) return [];

        var requestIds = matches.Values.Select(details => details.Id).Distinct().ToArray();
        var visibleRequests = await VisibleMaintenance(organizationId, userId, null)
            .Where(request => requestIds.Contains(request.Id)).Select(request => new { request.Id, request.PropertyId, request.UnitId })
            .ToDictionaryAsync(request => request.Id, cancellationToken);
        return matches.Where(entry => visibleRequests.TryGetValue(entry.Value.Id, out var request) &&
                request.PropertyId == entry.Value.PropertyId && request.UnitId == entry.Value.UnitId)
            .ToDictionary(entry => entry.Key, entry => $"/landlord/maintenance/{entry.Value.Id}");
    }

    private static MaintenanceResultReference? ReadMaintenanceConfirmationReceipt(string operation, string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            if (operation == MaintenanceCreationOperation)
            {
                var result = JsonSerializer.Deserialize<MaintenanceApiResult<MaintenanceRequestDetailDto>>(payload, MaintenanceConfirmationJson);
                return result is { Code: MaintenanceApiResultCode.Success, Value: { Id: > 0 } details }
                    ? new(details.Id, details.PropertyId, details.UnitId) : null;
            }

            var mutation = JsonSerializer.Deserialize<MaintenanceApiResult<MaintenanceResultReference>>(payload, MaintenanceConfirmationJson);
            return mutation is { Code: MaintenanceApiResultCode.Success, Value: { Id: > 0 } reference } ? reference : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string MaintenanceConfirmationKey(WrenActionConfirmation confirmation) => confirmation.RequestedByMessageId is long draftId
        ? $"wren-maintenance-draft:{confirmation.OrganizationId}:{confirmation.ConversationId}:{draftId}"
        : $"wren-maintenance-confirmation:{confirmation.OrganizationId}:{confirmation.Id}";
}
