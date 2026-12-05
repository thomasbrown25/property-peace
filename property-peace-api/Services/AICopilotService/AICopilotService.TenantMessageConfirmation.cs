using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private static readonly JsonSerializerOptions TenantMessageJson = new(JsonSerializerDefaults.Web);
    private const int SmsMessageLimit = WrenTenantMessageSender.SmsMessageLimit;
    private const int EmailMessageLimit = 4000;
    private const string TenantMessageConfirmationLabel = "Send tenant message";
    private const string SubmissionUncertain = "The submission outcome is unknown. Check delivery before sending again.";

    private sealed record TenantMessageTarget(string FirstName, string LastName, string? Email, string? Phone)
    {
        public string Name => JoinTenantMessageName(FirstName, LastName);
        public string? Destination(string channel) => (channel == "sms" ? Phone : Email)?.Trim();
    }

    private sealed record TenantMessageRentFacts(decimal Overdue, decimal TotalRentDue, DateTime? OldestOverdueDate);
    private sealed record WrenTenantMessagePayload(long TenantId, long LeaseId, long PropertyId, string Channel,
        string Message, string TargetFingerprint, TenantMessageRentFacts? RentFacts);

    private Task<TenantMessageTarget?> ReadTenantMessageTargetAsync(long organizationId, long propertyId, long leaseId,
        long tenantId, CancellationToken cancellationToken) =>
        _dataContext.TenantLeases.AsNoTracking()
            .Where(link => link.TenantId == tenantId && link.LeaseId == leaseId &&
                link.Tenant.OrganizationId == organizationId && !link.Tenant.IsDeleted &&
                link.Lease.OrganizationId == organizationId && link.Lease.IsActive && !link.Lease.IsDeleted &&
                (link.Lease.Unit.OrganizationId == null || link.Lease.Unit.OrganizationId == organizationId) &&
                link.Lease.Unit.PropertyId == propertyId && !link.Lease.Unit.Property.IsDeleted &&
                link.Lease.Unit.Property.OrganizationId == organizationId)
            .Select(link => new TenantMessageTarget(link.Tenant.Firstname, link.Tenant.Lastname, link.Tenant.Email, link.Tenant.PhoneNumber))
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<TenantMessageRentFacts?> ReadTenantMessageRentFactsAsync(long organizationId, long propertyId,
        long leaseId, long tenantId)
    {
        var result = await _rentCollectionService.GetRentCollection(organizationId, propertyId, includeLifetime: true);
        if (result is not { Success: true, Data.RentRecords: { } records }) return null;
        var rent = records.SingleOrDefault(record => record.LeaseId == leaseId && record.PropertyId == propertyId);
        return rent is { RentDueIsOverdue: true, OverdueAmount: > 0, ProcessingPaymentCount: 0 } &&
            rent.Tenants.Any(tenant => tenant.Id == tenantId && tenant.IsActive)
            ? new(rent.OverdueAmount, rent.RentDue, rent.OldestOverdueRentDueDate)
            : null;
    }

    private static string FingerprintTenantTarget(TenantMessageTarget target, string channel) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{target.Name}\n{channel}\n{target.Destination(channel)}")));

    private static WrenActionConfirmation CreateTenantMessageConfirmation(long organizationId, long userId, long conversationId,
        long requestedByMessageId, WrenTenantMessagePayload payload) => new()
    {
        OrganizationId = organizationId,
        UserId = userId,
        ConversationId = conversationId,
        RequestedByMessageId = requestedByMessageId,
        ActionType = WrenActionTypes.SendTenantMessage,
        FriendlyLabel = TenantMessageConfirmationLabel,
        ActionPayloadJson = JsonSerializer.Serialize(payload, TenantMessageJson),
        ExpiresAt = DateTime.UtcNow.AddMinutes(15)
    };

    private static WrenTenantMessagePayload? ReadTenantMessagePayload(WrenActionConfirmation confirmation)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<WrenTenantMessagePayload>(confirmation.ActionPayloadJson, TenantMessageJson);
            return payload is { TenantId: > 0, LeaseId: > 0, PropertyId: > 0, Message.Length: > 0, TargetFingerprint.Length: 64 } &&
                payload.Channel is "sms" or "email" && payload.Message.Length <= (payload.Channel == "sms" ? SmsMessageLimit : EmailMessageLimit)
                ? payload : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A newer turn can edit the wording, change the recipient or channel, or abandon the draft.
    // Check the ledger of user turns in the same conditional write that consumes the approval.
    private IQueryable<WrenActionConfirmation> CurrentTenantMessagePreview(IQueryable<WrenActionConfirmation> query) =>
        query.Where(confirmation => confirmation.RequestedByMessageId != null && !confirmation.Conversation.IsArchived &&
            !_dataContext.WrenMessages.Any(message => message.ConversationId == confirmation.ConversationId &&
                message.Role == "user" && message.Id > confirmation.RequestedByMessageId.Value));

    private IQueryable<WrenActionConfirmation> TenantMessageConfirmationScope(WrenActionConfirmation snapshot) =>
        _dataContext.WrenActionConfirmations.Where(item => item.Id == snapshot.Id &&
            item.OrganizationId == snapshot.OrganizationId && item.UserId == snapshot.UserId && item.ConversationId == snapshot.ConversationId);

    private async Task SupersedeTenantMessagePreviewsAsync(WrenConversation conversation, long userMessageId, CancellationToken cancellationToken)
    {
        const string message = "That send preview is no longer current. Review a new preview before sending. Nothing was sent.";
        var pending = _dataContext.WrenActionConfirmations.Where(item => item.ConversationId == conversation.Id &&
            item.OrganizationId == conversation.OrganizationId && item.UserId == conversation.UserId &&
            item.ActionType == WrenActionTypes.SendTenantMessage && item.Status == "pending" && item.RequestedByMessageId < userMessageId);
        var now = DateTime.UtcNow;
        if (_dataContext.Database.IsRelational())
        {
            await pending.ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, "stale")
                .SetProperty(item => item.ResolvedAt, now).SetProperty(item => item.ResolutionMessage, message), cancellationToken);
            return;
        }

        var previews = await pending.ToListAsync(cancellationToken);
        if (previews.Count == 0) return;
        foreach (var preview in previews)
        {
            preview.Status = "stale";
            preview.ResolvedAt = now;
            preview.ResolutionMessage = message;
        }
        await _dataContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<ServiceResponse<WrenConfirmationResultDto>> ResolveTenantMessageAsync(WrenActionConfirmation confirmation,
        bool confirm, IEnumerable<string?> sensitiveValues, CancellationToken cancellationToken)
    {
        var authority = await AuthorizeWrenActionAsync(confirmation.ActionType, confirmation.OrganizationId, confirmation.UserId, cancellationToken);
        if (!authority.IsAvailable || !authority.Action.ConfirmationRequired)
            return await FinishTenantMessageAsync(confirmation, "pending", "denied", "permission_denied",
                "You no longer have permission to send this message. Nothing was sent.", sensitiveValues, cancellationToken);
        if (confirmation.ExpiresAt <= DateTime.UtcNow)
            return await FinishTenantMessageAsync(confirmation, "pending", "expired", "expired",
                "The send confirmation expired. Nothing was sent.", sensitiveValues, cancellationToken);
        if (!confirm)
            return await FinishTenantMessageAsync(confirmation, "pending", "declined", "declined",
                "Message declined. Nothing was sent.", sensitiveValues, cancellationToken);

        var payload = ReadTenantMessagePayload(confirmation);
        if (payload is null || _tenantMessageSender is null)
            return await FinishTenantMessageAsync(confirmation, "pending", "failed", "invalid_payload",
                "This message could not be sent. Ask Wren to prepare it again.", sensitiveValues, cancellationToken);

        if (!await TransitionTenantMessageAsync(confirmation, "pending", "submitting", SubmissionUncertain, cancellationToken, requireCurrentPreview: true))
        {
            var existing = await TenantMessageConfirmationScope(confirmation).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (existing?.Status == "pending")
            {
                var expired = existing.ExpiresAt <= DateTime.UtcNow;
                return await FinishTenantMessageAsync(existing, "pending", expired ? "expired" : "stale", expired ? "expired" : "stale_preview",
                    expired ? "The send confirmation expired. Nothing was sent." :
                        "That send preview is no longer current. Review a new preview before sending. Nothing was sent.",
                    sensitiveValues, cancellationToken);
            }
            return TenantMessageResult(existing, sensitiveValues);
        }

        // The submission marker committed before any provider call. A replay may report an
        // uncertain result, but it can never resubmit the approved message.
        string destination;
        try
        {
            if (payload.RentFacts is { } expected && await ReadTenantMessageRentFactsAsync(confirmation.OrganizationId,
                payload.PropertyId, payload.LeaseId, payload.TenantId) != expected)
                return await FinishTenantMessageAsync(confirmation, "submitting", "denied", "balance_changed",
                    "The rent details changed or could not be verified. Review a new draft. Nothing was sent.", sensitiveValues, cancellationToken);

            var currentAuthority = await AuthorizeWrenActionAsync(confirmation.ActionType, confirmation.OrganizationId, confirmation.UserId, cancellationToken);
            if (!currentAuthority.IsAvailable || !await CurrentTenantMessagePreview(TenantMessageConfirmationScope(confirmation)).AnyAsync(cancellationToken))
                return await FinishTenantMessageAsync(confirmation, "submitting", "stale", "stale_preview",
                    "That send preview is no longer current. Nothing was sent.", sensitiveValues, cancellationToken);

            var inScope = await _dataContext.WrenConversations.AsNoTracking().AnyAsync(item => item.Id == confirmation.ConversationId &&
                item.OrganizationId == confirmation.OrganizationId && item.UserId == confirmation.UserId && !item.IsArchived &&
                (item.PropertyId == null || item.PropertyId == payload.PropertyId), cancellationToken);
            var target = inScope ? await ReadTenantMessageTargetAsync(confirmation.OrganizationId, payload.PropertyId,
                payload.LeaseId, payload.TenantId, cancellationToken) : null;
            var verifiedDestination = target?.Destination(payload.Channel);
            if (target is null || string.IsNullOrWhiteSpace(verifiedDestination) || FingerprintTenantTarget(target, payload.Channel) != payload.TargetFingerprint)
                return await FinishTenantMessageAsync(confirmation, "submitting", "denied", "contact_changed",
                    "The tenant, lease, or contact channel changed. Review a new preview. Nothing was sent.", sensitiveValues, cancellationToken);
            destination = verifiedDestination;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return await FinishTenantMessageAsync(confirmation, "submitting", "failed", "verification_failed",
                "I couldn’t verify the tenant message details. Nothing was sent.", sensitiveValues, cancellationToken);
        }

        if (confirmation.ExpiresAt <= DateTime.UtcNow)
            return await FinishTenantMessageAsync(confirmation, "submitting", "expired", "expired",
                "The send confirmation expired. Nothing was sent.", sensitiveValues, cancellationToken);

        WrenTenantMessageSubmission submission;
        try
        {
            submission = await _tenantMessageSender.SendAsync(new(confirmation.OrganizationId, payload.TenantId, payload.Channel,
                destination, payload.Message, $"wren-confirmation-{confirmation.Id}"), cancellationToken);
        }
        catch (Exception)
        {
            submission = WrenTenantMessageSubmission.Unknown("provider_exception");
        }

        var (status, outcome, message) = submission.Status switch
        {
            WrenTenantMessageSubmissionStatus.Accepted => ("completed", "provider_accepted",
                "The provider accepted the message. Delivery has not been confirmed."),
            WrenTenantMessageSubmissionStatus.Failed => ("failed", "provider_failed",
                "The provider did not accept the message. Nothing was sent."),
            _ => ("unknown", "provider_unknown", SubmissionUncertain)
        };
        return await FinishTenantMessageAsync(confirmation, "submitting", status, outcome, message, sensitiveValues, CancellationToken.None);
    }

    private async Task<bool> TransitionTenantMessageAsync(WrenActionConfirmation confirmation, string expectedStatus, string status,
        string message, CancellationToken cancellationToken, bool requireCurrentPreview = false)
    {
        var now = DateTime.UtcNow;
        var candidate = TenantMessageConfirmationScope(confirmation).Where(item => item.Status == expectedStatus);
        if (requireCurrentPreview) candidate = CurrentTenantMessagePreview(candidate).Where(item => item.ExpiresAt > now);
        if (_dataContext.Database.IsRelational())
            return await candidate.ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, status)
                .SetProperty(item => item.ResolvedAt, now)
                .SetProperty(item => item.ResolutionMessage, message), cancellationToken) == 1;

        var current = await candidate.SingleOrDefaultAsync(cancellationToken);
        if (current == null) return false;
        current.Status = status;
        current.ResolvedAt = now;
        current.ResolutionMessage = message;
        await _dataContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<ServiceResponse<WrenConfirmationResultDto>> FinishTenantMessageAsync(WrenActionConfirmation confirmation,
        string expectedStatus, string status, string outcome, string message, IEnumerable<string?> sensitiveValues, CancellationToken cancellationToken)
    {
        var changed = await TransitionTenantMessageAsync(confirmation, expectedStatus, status, message, cancellationToken);
        if (changed)
        {
            _dataContext.WrenAuditRecords.Add(new WrenAuditRecord
            {
                OrganizationId = confirmation.OrganizationId, UserId = confirmation.UserId, ConversationId = confirmation.ConversationId,
                ConfirmationId = confirmation.Id, EventKey = $"tenant-message-terminal:{confirmation.Id}",
                EventType = "tenant_message_submission", Outcome = outcome, Detail = "tenant message payload=redacted",
                CreatedAt = DateTime.UtcNow
            });
            await _dataContext.SaveChangesAsync(cancellationToken);
        }
        var current = await TenantMessageConfirmationScope(confirmation).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return TenantMessageResult(current, sensitiveValues);
    }

    private static ServiceResponse<WrenConfirmationResultDto> TenantMessageResult(WrenActionConfirmation? confirmation,
        IEnumerable<string?> sensitiveValues) => confirmation is null
        ? ServiceResponse<WrenConfirmationResultDto>.CreateError("Confirmation not found.", statusCode: 404)
        : ServiceResponse<WrenConfirmationResultDto>.CreateSuccess(ToConfirmationResult(confirmation,
            confirmation.ResolutionMessage ?? "This send confirmation could not be resolved.", sensitiveValues));
}
