using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const RegexOptions PaymentInputOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex PaymentWriteIntent = new(
        @"^\s*(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:(?:can|could|would|will)\s+you\s+)?(?:please\s+)?(?<verb>record|add|log|enter|update|change|edit|correct|delete|remove|void)\b(?<body>[^!?\r\n]{0,80}\bpayment\b.*)$",
        PaymentInputOptions);
    private static readonly Regex AdditionalPaymentCommand = new(
        @"(?:[;.!?]|\band\b)\s+(?:please\s+)?(?:record|add|log|enter|update|change|edit|correct|delete|remove|void)\b[^!?\r\n]{0,80}\bpayment\b",
        PaymentInputOptions);
    private static readonly Regex PaymentIdReference = new(
        @"\b(?:payment|receipt)\s*(?:number|id)?\s*#?\s*(?<id>[1-9][0-9]*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex LeaseIdReference = new(
        @"\blease\s*(?:number|id)?\s*#?\s*(?<id>[1-9][0-9]*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PaymentAmount = new(
        @"\$\s*(?<amount>[0-9][0-9,.]*)", PaymentInputOptions);
    private static readonly Regex ValidPaymentAmount = new(
        @"^(?:[0-9]{1,8}|[0-9]{1,3}(?:,[0-9]{3})+)\b(?:\.[0-9]{1,2})?$", PaymentInputOptions);
    private static readonly Regex PaymentDate = new(
        @"\b(?:on|dated)\s+(?<date>\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}/\d{4})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PaymentReferenceInput = new(
        @"\b(?:reference|check)\s*(?:number|no\.?|#)?\s*(?<reference>[A-Za-z0-9][A-Za-z0-9 -]{0,90})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PaymentDateToken = new(@"\b(?:on\s+[0-9]|dated\s+\S)", PaymentInputOptions);

    private sealed record WrenPaymentTurn(WrenChatResponseDto Response, WrenActionConfirmation? Confirmation = null,
        string?[]? DisplayValues = null);
    private sealed record PaymentMutationPayload(string Kind, long? LeaseId, long? PaymentId, decimal? Amount,
        DateTime? PaymentDate, string? Reference, decimal? ExpectedAmount, DateTime? ExpectedPaymentDate,
        string? ExpectedReference, string? ExpectedMethod, string? ExpectedStatus, long? ExpectedCreatedByUserId);
    private sealed record PaymentMutationResult(long? PaymentId, long? LeaseId);

    private static string? PaymentConfirmationOperation(string actionType) => actionType switch
    {
        WrenActionTypes.CreateRentPayment => "wren.payment.manual.create",
        WrenActionTypes.UpdateRentPayment => "wren.payment.manual.update",
        WrenActionTypes.DeleteRentPayment => "wren.payment.manual.delete",
        _ => null
    };

    private async Task<WrenPaymentTurn?> TryBuildPaymentMutationAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, string rawInput, CancellationToken cancellationToken)
    {
        var command = PaymentWriteIntent.Match(rawInput);
        if (!command.Success) return null;
        var actionType = command.Groups["verb"].Value.ToLowerInvariant() switch
        {
            "record" or "add" or "log" or "enter" => WrenActionTypes.CreateRentPayment,
            "delete" or "remove" or "void" => WrenActionTypes.DeleteRentPayment,
            _ => WrenActionTypes.UpdateRentPayment
        };

        static WrenPaymentTurn Reply(string message) => new(new WrenChatResponseDto
        {
            Content = message,
            ConversationTitle = "Rent payment"
        });

        if (AdditionalPaymentCommand.IsMatch(command.Groups["body"].Value))
            return Reply("Please ask me to record, update, or delete one rent payment at a time.");

        if (_paymentService is null || !(await AuthorizeWrenActionAsync(actionType, organizationId, userId, cancellationToken)).IsAvailable)
            return Reply("You need rent payment management access in this workspace to make that change.");

        var paymentMatches = PaymentIdReference.Matches(rawInput);
        if (paymentMatches.Count > 1) return Reply("Please provide one payment number at a time.");
        var paymentMatch = paymentMatches.FirstOrDefault();
        var paymentId = paymentMatch is { Success: true } && long.TryParse(paymentMatch.Groups["id"].Value, out var parsedPaymentId) ? parsedPaymentId : (long?)null;
        var leaseMatches = LeaseIdReference.Matches(rawInput);
        if (leaseMatches.Count > 1) return Reply("Please provide one lease number at a time.");
        var leaseMatch = leaseMatches.FirstOrDefault();
        var leaseId = leaseMatch != null && long.TryParse(leaseMatch.Groups["id"].Value, out var parsedLeaseId) ? parsedLeaseId : (long?)null;
        var amountMatches = PaymentAmount.Matches(rawInput);
        if (amountMatches.Count > 1) return Reply("Please provide one payment amount at a time.");
        var amountMatch = amountMatches.FirstOrDefault();
        var amountText = amountMatch?.Groups["amount"].Value.TrimEnd('.') ?? string.Empty;
        var amount = amountMatch != null && ValidPaymentAmount.IsMatch(amountText) &&
            (amountMatch.Index == 0 || rawInput[amountMatch.Index - 1] != '-') && decimal.TryParse(amountText,
            NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedAmount) ? parsedAmount : (decimal?)null;
        var dateMatch = PaymentDate.Match(rawInput);
        var paymentDate = dateMatch.Success && DateTime.TryParse(dateMatch.Groups["date"].Value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out var parsedDate) ? parsedDate.Date : (DateTime?)null;
        if (PaymentDateToken.IsMatch(rawInput) && paymentDate is null)
            return Reply("Please provide the payment date as YYYY-MM-DD or MM/DD/YYYY.");
        if (rawInput.Contains('$') && amount is null)
            return Reply("Please provide the payment amount as a valid dollar amount.");
        var referenceMatch = PaymentReferenceInput.Match(rawInput);
        var reference = referenceMatch.Success ? referenceMatch.Groups["reference"].Value.Trim() : null;

        if (actionType == WrenActionTypes.CreateRentPayment)
        {
            if (leaseId is null || amount is not > 0)
                return Reply("Tell me the lease number and payment amount, for example: record a $1,250 rent payment for lease 42.");
            if (amount > 10_000_000m)
                return Reply("That payment amount is too large to record. Please check the amount and try again.");
            var lease = await _dataContext.Leases.AsNoTracking().Where(lease => lease.Id == leaseId && !lease.IsDeleted &&
                    lease.Unit.Property.OrganizationId == organizationId && !lease.Unit.Property.IsDeleted &&
                    (conversation.PropertyId == null || lease.Unit.PropertyId == conversation.PropertyId))
                .Select(lease => new { lease.Id, PropertyName = lease.Unit.Property.Name, UnitName = lease.Unit.Name }).SingleOrDefaultAsync(cancellationToken);
            if (lease is null) return Reply("I couldn’t find that lease in this workspace.");
            var payload = new PaymentMutationPayload("create", leaseId, null, amount, paymentDate ?? DateTime.Today,
                reference, null, null, null, null, null, null);
            var confirmation = NewPaymentConfirmation(organizationId, userId, conversation.Id, userMessageId, actionType, payload,
                "Record rent payment", $"Record {amount.Value:C2} for lease {lease.Id} on {(paymentDate ?? DateTime.Today):MMMM d, yyyy}? Confirm to add it.");
            return new WrenPaymentTurn(new WrenChatResponseDto
            {
                Content = $"I’m ready to record {amount.Value:C2} for lease {lease.Id} at {lease.PropertyName} {lease.UnitName} on {(paymentDate ?? DateTime.Today):MMMM d, yyyy}. Confirm to add it.", ConversationTitle = "Rent payment",
                PendingConfirmation = ToPendingConfirmation(confirmation, $"Record {amount.Value:C2} for lease {lease.Id} on {(paymentDate ?? DateTime.Today):MMMM d, yyyy}?"),
                Items = [new() { Title = $"Lease {lease.Id} · {lease.PropertyName}", Detail = lease.UnitName, Value = $"{amount.Value:C2} · {(paymentDate ?? DateTime.Today):MMM d, yyyy}" }]
            }, confirmation, [lease.PropertyName, lease.UnitName]);
        }

        if (paymentId is null)
            return Reply("Tell me the payment number to change or delete, for example: update payment 35 to $1,250.");
        var payment = await _dataContext.Payments.AsNoTracking().Where(payment => payment.Id == paymentId && !payment.Lease.IsDeleted &&
                payment.Lease.Unit.Property.OrganizationId == organizationId && !payment.Lease.Unit.Property.IsDeleted &&
                (conversation.PropertyId == null || payment.Lease.Unit.PropertyId == conversation.PropertyId))
            .Select(payment => new { payment.Id, payment.LeaseId, payment.Amount, payment.PaymentDate, payment.Reference,
                payment.Method, payment.Status, payment.CreatedByUserId, payment.FeeId, payment.DepositId,
                payment.StripePaymentIntentId, payment.StripeChargeId, PropertyName = payment.Lease.Unit.Property.Name,
                PropertyLandlordId = payment.Lease.Unit.Property.LandlordId })
            .SingleOrDefaultAsync(cancellationToken);
        if (payment is null) return Reply("I couldn’t find that payment in this workspace.");
        if (payment.FeeId.HasValue || payment.DepositId.HasValue || !string.IsNullOrWhiteSpace(payment.StripePaymentIntentId) ||
            !string.IsNullOrWhiteSpace(payment.StripeChargeId))
            return Reply("That payment is managed by a fee, deposit, or online provider record and can’t be changed here.");
        if (actionType == WrenActionTypes.DeleteRentPayment && payment.CreatedByUserId != userId && payment.PropertyLandlordId != userId)
            return Reply("You can delete payments you recorded or payments for properties you own.");

        if (actionType == WrenActionTypes.UpdateRentPayment && amount is null && paymentDate is null && reference is null)
            return Reply("Tell me what to change, such as the amount, date, or reference.");
        if (amount is <= 0 || amount > 10_000_000m)
            return Reply("Please provide a payment amount greater than zero.");

        var kind = actionType == WrenActionTypes.DeleteRentPayment ? "delete" : "update";
        var payloadForExisting = new PaymentMutationPayload(kind, payment.LeaseId, payment.Id, amount, paymentDate, reference,
            payment.Amount, payment.PaymentDate, payment.Reference, payment.Method, payment.Status, payment.CreatedByUserId);
        var prompt = kind == "delete"
            ? $"Delete payment {payment.Id} for {payment.Amount:C2} dated {payment.PaymentDate:MMMM d, yyyy}?"
            : $"Update payment {payment.Id}? Confirm to apply the requested change.";
        var label = kind == "delete" ? "Delete rent payment" : "Update rent payment";
        var existingConfirmation = NewPaymentConfirmation(organizationId, userId, conversation.Id, userMessageId, actionType,
            payloadForExisting, label, prompt);
        return new WrenPaymentTurn(new WrenChatResponseDto
        {
            Content = kind == "delete"
                ? $"I’m ready to delete payment {payment.Id}, {payment.Amount:C2} dated {payment.PaymentDate:MMMM d, yyyy}. Confirm to delete it."
                : $"I’m ready to update payment {payment.Id}. Confirm the changes below to apply them.",
            ConversationTitle = "Rent payment", PendingConfirmation = ToPendingConfirmation(existingConfirmation, prompt),
            Items = [new() { Title = $"Payment {payment.Id} · {payment.PropertyName}",
                Detail = kind == "delete" ? $"{payment.Amount:C2} on {payment.PaymentDate:MMM d, yyyy}" : BuildPaymentChangeDetail(payment.Amount, payment.PaymentDate, payment.Reference, amount, paymentDate, reference),
                Value = kind == "delete" ? "Delete" : "Update" }]
        }, existingConfirmation, [payment.PropertyName]);
    }

    private static WrenActionConfirmation NewPaymentConfirmation(long organizationId, long userId, long conversationId,
        long userMessageId, string actionType, PaymentMutationPayload payload, string label, string prompt) => new()
    {
        OrganizationId = organizationId, UserId = userId, ConversationId = conversationId, RequestedByMessageId = userMessageId,
        ActionType = actionType, FriendlyLabel = label, ActionPayloadJson = JsonSerializer.Serialize(payload, MaintenanceConfirmationJson),
        ExpiresAt = DateTime.UtcNow.AddMinutes(15)
    };

    private static WrenPendingConfirmationDto ToPendingConfirmation(WrenActionConfirmation confirmation, string prompt) => new()
    {
        ActionLabel = confirmation.FriendlyLabel, Status = "pending", ExpiresAt = confirmation.ExpiresAt, Prompt = prompt
    };

    private static string BuildPaymentChangeDetail(decimal currentAmount, DateTime currentPaymentDate, string? currentReference,
        decimal? amount, DateTime? paymentDate, string? reference)
    {
        var changes = new List<string>();
        if (amount.HasValue) changes.Add($"Amount {currentAmount:C2} → {amount.Value:C2}");
        if (paymentDate.HasValue) changes.Add($"Date {currentPaymentDate:MMM d, yyyy} → {paymentDate.Value:MMM d, yyyy}");
        if (reference is not null) changes.Add("Reference updated");
        return string.Join(" · ", changes);
    }

    private static PaymentMutationPayload? ReadPaymentMutationPayload(WrenActionConfirmation confirmation)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<PaymentMutationPayload>(confirmation.ActionPayloadJson, MaintenanceConfirmationJson);
            return payload switch
            {
                { Kind: "create", LeaseId: > 0, PaymentId: null, Amount: > 0 and <= 10_000_000m, PaymentDate: not null } when confirmation.ActionType == WrenActionTypes.CreateRentPayment => payload,
                { Kind: "update", LeaseId: > 0, PaymentId: > 0, ExpectedAmount: not null, ExpectedPaymentDate: not null } when confirmation.ActionType == WrenActionTypes.UpdateRentPayment &&
                    (payload.Amount.HasValue || payload.PaymentDate.HasValue || payload.Reference is not null) => payload,
                { Kind: "delete", LeaseId: > 0, PaymentId: > 0, ExpectedAmount: not null, ExpectedPaymentDate: not null } when confirmation.ActionType == WrenActionTypes.DeleteRentPayment => payload,
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    private async Task<MaintenanceApiResult<PaymentMutationResult>> ExecutePaymentMutationAsync(WrenActionConfirmation snapshot,
        CancellationToken cancellationToken)
    {
        var current = await ClaimMaintenanceConfirmationAsync(snapshot, cancellationToken);
        var payload = ReadPaymentMutationPayload(current);
        if (payload is null || _paymentService is null)
            throw new MaintenanceConfirmationRejection("failed", "invalid_payload", "This payment draft could not be used. Ask Wren to prepare it again.");
        var conversationScope = await _dataContext.WrenConversations.AsNoTracking().Where(conversation =>
                conversation.Id == current.ConversationId && conversation.OrganizationId == current.OrganizationId &&
                conversation.UserId == current.UserId && !conversation.IsArchived)
            .Select(conversation => new { conversation.PropertyId }).SingleOrDefaultAsync(cancellationToken);
        if (conversationScope is null) throw PaymentScopeChanged();
        var conversationPropertyId = conversationScope.PropertyId;

        if (payload.Kind == "create")
        {
            var leaseExists = await _dataContext.Leases.AsNoTracking().AnyAsync(lease => lease.Id == payload.LeaseId && !lease.IsDeleted &&
                lease.Unit.Property.OrganizationId == current.OrganizationId && !lease.Unit.Property.IsDeleted &&
                (conversationPropertyId == null || lease.Unit.PropertyId == conversationPropertyId), cancellationToken);
            if (!leaseExists) throw PaymentScopeChanged();
            var created = await _paymentService.AddManualPayment(new AddPaymentDto
            {
                LeaseId = payload.LeaseId!.Value, Amount = payload.Amount!.Value, PaymentDate = payload.PaymentDate!.Value,
                Reference = payload.Reference ?? string.Empty, CreatedByUserId = current.UserId, Method = "Manual Entry", Status = "Completed"
            }, current.OrganizationId);
            if (!created.Success) throw new MaintenanceConfirmationRejection("failed", "payment_create_failed", "The rent payment could not be recorded. Review the lease and try again.");
            var added = created.Data?.OrderByDescending(payment => payment.Id).FirstOrDefault(payment => payment.LeaseId == payload.LeaseId &&
                payment.CreatedByUserId == current.UserId && payment.Amount == payload.Amount && payment.PaymentDate.Date == payload.PaymentDate.Value.Date);
            if (added is null) throw new InvalidOperationException("The recorded payment could not be identified.");
            FinalizeMaintenanceConfirmation(current, "completed", "completed", "Rent payment recorded.");
            return MaintenanceApiResult<PaymentMutationResult>.Success(new(added.Id, added.LeaseId));
        }

        if (_dataContext.Database.IsSqlServer())
        {
            await _dataContext.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT payment.Id FROM [financial].[Payments] AS payment WITH (UPDLOCK, HOLDLOCK)
                INNER JOIN [lease].[Leases] AS lease ON lease.Id = payment.LeaseId
                INNER JOIN [property].[Units] AS unit ON unit.Id = lease.UnitId
                INNER JOIN [property].[Properties] AS property ON property.Id = unit.PropertyId
                WHERE payment.Id = {payload.PaymentId} AND payment.LeaseId = {payload.LeaseId}
                    AND property.OrganizationId = {current.OrganizationId} AND property.IsDeleted = 0 AND lease.IsDeleted = 0;
                """, cancellationToken);
        }
        var target = await _dataContext.Payments.AsNoTracking().Where(payment => payment.Id == payload.PaymentId && !payment.Lease.IsDeleted &&
                payment.LeaseId == payload.LeaseId && payment.Lease.Unit.Property.OrganizationId == current.OrganizationId && !payment.Lease.Unit.Property.IsDeleted &&
                (conversationPropertyId == null || payment.Lease.Unit.PropertyId == conversationPropertyId))
            .Select(payment => new { payment.Id, payment.Amount, payment.PaymentDate, payment.Reference, payment.Method, payment.Status,
                payment.CreatedByUserId, payment.FeeId, payment.DepositId, payment.StripePaymentIntentId, payment.StripeChargeId })
            .SingleOrDefaultAsync(cancellationToken);
        if (target is null || target.FeeId.HasValue || target.DepositId.HasValue || !string.IsNullOrWhiteSpace(target.StripePaymentIntentId) ||
            !string.IsNullOrWhiteSpace(target.StripeChargeId)) throw PaymentScopeChanged();
        if (target.Amount != payload.ExpectedAmount || target.PaymentDate != payload.ExpectedPaymentDate ||
            !string.Equals(target.Reference, payload.ExpectedReference, StringComparison.Ordinal) ||
            !string.Equals(target.Method, payload.ExpectedMethod, StringComparison.Ordinal) ||
            !string.Equals(target.Status, payload.ExpectedStatus, StringComparison.Ordinal) || target.CreatedByUserId != payload.ExpectedCreatedByUserId)
            throw PaymentChanged();

        if (payload.Kind == "update")
        {
            var updated = await _paymentService.UpdatePayment(target.Id, new UpdatePaymentDto
            {
                Amount = payload.Amount, PaymentDate = payload.PaymentDate, Reference = payload.Reference
            }, current.OrganizationId);
            if (!updated.Success) throw new MaintenanceConfirmationRejection("failed", "payment_update_failed", "The rent payment could not be updated. Review it and ask Wren to prepare the change again.");
            FinalizeMaintenanceConfirmation(current, "completed", "completed", "Rent payment updated.");
            return MaintenanceApiResult<PaymentMutationResult>.Success(new(target.Id, payload.LeaseId));
        }

        var deleted = await _paymentService.DeletePayment(target.Id, current.UserId);
        if (!deleted.Success) throw new MaintenanceConfirmationRejection("failed", "payment_delete_failed", "The rent payment could not be deleted. Review it and ask Wren to prepare the change again.");
        FinalizeMaintenanceConfirmation(current, "completed", "completed", "Rent payment deleted.");
        return MaintenanceApiResult<PaymentMutationResult>.Success(new(target.Id, payload.LeaseId));
    }

    private static MaintenanceConfirmationRejection PaymentScopeChanged() => new("failed", "invalid_scope",
        "This payment is no longer available in this workspace. Review the current payment and ask Wren to prepare the change again.");
    private static MaintenanceConfirmationRejection PaymentChanged() => new("failed", "version_conflict",
        "This payment changed after the draft was prepared. Review the current payment and ask Wren to prepare the change again.");
}
