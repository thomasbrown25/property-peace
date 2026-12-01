using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const RegexOptions PropertyRenameOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex PropertyRenameIntent = new(
        @"^\s*(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:(?:can|could|would|will)\s+you\s+)?(?:please\s+)?(?:rename|change)\s+(?:(?:the\s+)?(?:this|that|current|selected)\s+property|(?:the\s+)?property\s+name)\s+to\s+(?<name>[^!?\r\n]{1,120}?)\s*[.!?]?\s*$",
        PropertyRenameOptions);

    private sealed record PropertyRenamePayload(long PropertyId, string ExpectedName, string NewName);
    private sealed record PropertyRenameResult(long PropertyId);
    private sealed record WrenPropertyRenameTurn(WrenChatResponseDto Response,
        WrenActionConfirmation? Confirmation = null, string?[]? DisplayValues = null);

    private static string? PropertyConfirmationOperation(string actionType) => actionType == WrenActionTypes.RenameProperty
        ? "wren.property.name.rename"
        : null;

    // Chat supplies an explicit page property when available; otherwise the persisted conversation focus is used.
    private async Task<WrenPropertyRenameTurn?> TryBuildPropertyRenameMutationAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, long? contextPropertyId, string rawInput,
        CancellationToken cancellationToken)
    {
        var match = PropertyRenameIntent.Match(rawInput);
        if (!match.Success) return null;

        static WrenPropertyRenameTurn Reply(string message) => new(new WrenChatResponseDto
        {
            Content = message,
            ConversationTitle = "Property rename"
        });

        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.RenameProperty,
                organizationId, userId, cancellationToken)).IsAvailable)
            return Reply("You need property management access in this workspace to rename a property.");

        var newName = match.Groups["name"].Value.Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(newName) || newName.Length > 120)
            return Reply("Please provide a property name between 1 and 120 characters.");

        var focus = await ResolvePropertyReadFocusAsync(conversation, contextPropertyId, portfolio: false, cancellationToken);
        if (focus.Error != null) return Reply(focus.Error);
        if (focus.Focus?.PropertyId is not { } propertyId)
            return Reply("Which property should I rename? Open the property first, then ask me to rename this property.");

        var property = await _dataContext.Properties.AsNoTracking()
            .Where(item => item.Id == propertyId && item.OrganizationId == organizationId && !item.IsDeleted)
            .Select(item => new { item.Id, item.Name, item.StreetAddress })
            .SingleOrDefaultAsync(cancellationToken);
        if (property is null)
            return Reply("That property is no longer available in this workspace.");

        var oldName = property.Name ?? string.Empty;
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
            return Reply("That property already has that name.");

        var payload = new PropertyRenamePayload(property.Id, oldName, newName);
        var confirmation = new WrenActionConfirmation
        {
            OrganizationId = organizationId,
            UserId = userId,
            ConversationId = conversation.Id,
            RequestedByMessageId = userMessageId,
            ActionType = WrenActionTypes.RenameProperty,
            FriendlyLabel = "Rename property",
            ActionPayloadJson = JsonSerializer.Serialize(payload, MaintenanceConfirmationJson),
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        var displayName = string.IsNullOrWhiteSpace(oldName) ? property.StreetAddress : oldName.Trim();
        return new WrenPropertyRenameTurn(new WrenChatResponseDto
        {
            Content = $"I’m ready to rename {displayName} to {newName}. Confirm to apply the change.",
            ConversationTitle = "Property rename",
            PendingConfirmation = new WrenPendingConfirmationDto
            {
                ActionLabel = confirmation.FriendlyLabel,
                Status = "pending",
                Prompt = $"Rename {displayName} to {newName}?",
                ExpiresAt = confirmation.ExpiresAt
            },
            Items = [new() { Title = displayName, Detail = $"New name: {newName}", Value = "Rename" }]
        }, confirmation, [displayName, newName]);
    }

    private Task<ServiceResponse<WrenConfirmationResultDto>> ConfirmPropertyActionAsync(WrenActionConfirmation snapshot,
        string operation, IEnumerable<string?> sensitiveValues, CancellationToken cancellationToken) =>
        ConfirmWrenMutationAsync(snapshot, operation, ExecutePropertyRenameAsync, sensitiveValues, cancellationToken);

    private static PropertyRenamePayload? ReadPropertyRenamePayload(WrenActionConfirmation confirmation)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<PropertyRenamePayload>(confirmation.ActionPayloadJson, MaintenanceConfirmationJson);
            return payload is { PropertyId: > 0, ExpectedName: { Length: <= 120 }, NewName: { Length: > 0 and <= 120 } }
                && confirmation.ActionType == WrenActionTypes.RenameProperty
                ? payload
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? PropertyRenameResultRoute(WrenActionConfirmation confirmation) =>
        confirmation.Status == "completed" && ReadPropertyRenamePayload(confirmation) is { } payload
            ? $"/landlord/property/{payload.PropertyId}?tab=settings"
            : null;

    private async Task<MaintenanceApiResult<PropertyRenameResult>> ExecutePropertyRenameAsync(WrenActionConfirmation snapshot,
        CancellationToken cancellationToken)
    {
        var current = await ClaimMaintenanceConfirmationAsync(snapshot, cancellationToken);
        var payload = ReadPropertyRenamePayload(current);
        if (payload is null)
            throw new MaintenanceConfirmationRejection("failed", "invalid_payload", "This property rename draft could not be used. Ask Wren to prepare it again.");

        var property = await _dataContext.Properties.AsNoTracking()
            .Where(item => item.Id == payload.PropertyId && item.OrganizationId == current.OrganizationId && !item.IsDeleted)
            .Select(item => new { item.Id, item.Name })
            .SingleOrDefaultAsync(cancellationToken);
        if (property is null)
            throw PropertyRenameScopeChanged();
        if (!string.Equals(property.Name ?? string.Empty, payload.ExpectedName, StringComparison.Ordinal))
            throw PropertyRenameChanged();

        var duplicateName = await _dataContext.Properties.AsNoTracking().AnyAsync(item => item.Id != property.Id &&
            item.OrganizationId == current.OrganizationId && !item.IsDeleted && item.Name != null &&
            item.Name.ToLower().Trim() == payload.NewName.ToLower().Trim(), cancellationToken);
        if (duplicateName)
            throw new MaintenanceConfirmationRejection("failed", "duplicate_property_name", "A property already uses that name. Choose a different name and ask Wren to prepare the change again.");

        var affected = await _dataContext.Properties.Where(item => item.Id == payload.PropertyId &&
                item.OrganizationId == current.OrganizationId && !item.IsDeleted && (item.Name ?? string.Empty) == payload.ExpectedName)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Name, payload.NewName), cancellationToken);
        if (affected != 1)
        {
            var stillInScope = await _dataContext.Properties.AsNoTracking().AnyAsync(item => item.Id == payload.PropertyId &&
                item.OrganizationId == current.OrganizationId && !item.IsDeleted, cancellationToken);
            throw stillInScope ? PropertyRenameChanged() : PropertyRenameScopeChanged();
        }

        FinalizeMaintenanceConfirmation(current, "completed", "completed", "Property renamed.");
        return MaintenanceApiResult<PropertyRenameResult>.Success(new(property.Id));
    }

    private static MaintenanceConfirmationRejection PropertyRenameScopeChanged() => new("failed", "invalid_scope",
        "This property is no longer available in this workspace. Review it and ask Wren to prepare the change again.");

    private static MaintenanceConfirmationRejection PropertyRenameChanged() => new("failed", "version_conflict",
        "This property name changed after the draft was prepared. Review it and ask Wren to prepare the change again.");
}
