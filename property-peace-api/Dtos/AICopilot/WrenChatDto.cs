namespace brownstone_hub_api.Dtos.AICopilot
{
    public class WrenChatRequestDto
    {
        public string ClientRequestId { get; set; } = string.Empty;
        public long? ConversationId { get; set; }
        /// <summary>Creates a distinct conversation for an explicit New chat action.</summary>
        public bool ForceNewConversation { get; set; }
        public long? PropertyId { get; set; }
        public long? ContextPropertyId { get; set; }
        public long? ConfirmedContextPropertyId { get; set; }
        public long? PropertyContextChoiceMessageId { get; set; }
        public long? ContextMaintenanceRequestId { get; set; }
        public long? ContextChecklistId { get; set; }
        public long? ContextHandoffChecklistId { get; set; }
        public long? ContextLeaseId { get; set; }
        public long? ContextListingId { get; set; }
        public string? ClientTimeZone { get; set; }
        public string Message { get; set; } = string.Empty;
        public bool VoiceMode { get; set; }
        // Retained for backwards-compatible request binding. The server never trusts this history.
        public List<WrenChatMessageDto> History { get; set; } = [];
    }

    public class WrenChatMessageDto
    {
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
    }

    public class WrenChatResponseDto
    {
        internal long? ResolvedPaymentId { get; set; }
        internal string? VerifiedStreetAddress { get; set; }
        internal long? VerifiedResponsePropertyId { get; set; }
        public long ConversationId { get; set; }
        public long? ConversationPropertyId { get; set; }
        /// <summary>
        /// The property scope used to ground this individual response. This can be the whole
        /// portfolio even while the conversation remains pinned to a property for later turns.
        /// </summary>
        public WrenResponseScopeDto? ResponseScope { get; set; }
        /// <summary>True when this reply cleared one or more unfinished Wren drafts or confirmations.</summary>
        public bool DraftsDiscarded { get; set; }
        public bool ConversationReused { get; set; }
        public string ConversationTitle { get; set; } = string.Empty;
        public long UserMessageId { get; set; }
        public long AssistantMessageId { get; set; }
        public string Content { get; set; } = string.Empty;
        public string? FollowUpQuestion { get; set; }
        public string? ActivityLabel { get; set; }
        public string? ActivityStatus { get; set; }
        public List<WrenMetricDto> Metrics { get; set; } = [];
        public List<WrenResultItemDto> Items { get; set; } = [];
        /// <summary>
        /// Deterministic dashboard reconciliation rows. These are separate from the general
        /// result-item budget so both sides of the collection bridge remain complete.
        /// </summary>
        public WrenDashboardReconciliationDto? DashboardReconciliation { get; set; }
        public List<WrenSourceDto> Sources { get; set; } = [];
        public WrenNavigationDto? Navigation { get; set; }
        public WrenPropertyContextChoiceDto? PropertyContextChoice { get; set; }
        public WrenRecordPaymentPreviewDto? RecordPaymentPreview { get; set; }
        public WrenTenantMessageDraftDto? TenantMessageDraft { get; set; }
        public WrenChecklistPhotoDto? ChecklistPhoto { get; set; }
        public long? ChangedHandoffChecklistId { get; set; }
        public WrenPendingConfirmationDto? PendingConfirmation { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public string? VoiceReply { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public IReadOnlyList<string?>? VoiceDisplayValues { get; set; }
    }

    public sealed record WrenPropertyContextChoiceDto(long ChatPropertyId, string ChatPropertyName,
        long PagePropertyId, string PagePropertyName);

    public sealed record WrenResponseScopeDto(long? PropertyId);

    public sealed record WrenRecordPaymentPreviewDto(long LeaseId, long PropertyId, decimal? Amount, string? PaymentDate,
        string? Reference, string? PropertyName, string? UnitName, bool IsReadyForConfirmation);

    public sealed record WrenChecklistPhotoDto(long ChecklistId, long ItemId, string ItemLabel);

    public sealed record WrenTenantMessageDraftDto(string RecipientName, string Message);

    public class WrenMetricDto
    {
        public string Label { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public bool Money { get; set; }
    }

    public class WrenResultItemDto
    {
        public string Title { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public string? Value { get; set; }
    }

    public class WrenDashboardReconciliationDto
    {
        public List<WrenResultItemDto> ScheduledRent { get; set; } = [];
        public List<WrenResultItemDto> CashReceipts { get; set; } = [];
    }

    public class WrenSourceDto
    {
        public string Kind { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string WorkflowRoute { get; set; } = string.Empty;
        public string? RecordReference { get; set; }
        public DateTime RetrievedAtUtc { get; set; }
    }

    /// <summary>
    /// Server-authorized destination for a Wren response. This is never model-provided and is
    /// emitted only after the target record has been resolved within the current organization.
    /// </summary>
    public class WrenNavigationDto
    {
        public string Route { get; set; } = string.Empty;
        public bool Explicit { get; set; }
    }

    public class WrenConversationSummaryDto
    {
        public long Id { get; set; }
        public long? PropertyId { get; set; }
        public string Title { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public bool IsArchived { get; set; }
        public string? LastMessagePreview { get; set; }
    }

    public class WrenConversationDto : WrenConversationSummaryDto
    {
        public List<WrenStoredMessageDto> Messages { get; set; } = [];
    }

    public class WrenStoredMessageDto
    {
        public long Id { get; set; }
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public string? FollowUpQuestion { get; set; }
        public string? ActivityLabel { get; set; }
        public string? ActivityStatus { get; set; }
        public List<WrenMetricDto> Metrics { get; set; } = [];
        public List<WrenResultItemDto> Items { get; set; } = [];
        public WrenDashboardReconciliationDto? DashboardReconciliation { get; set; }
        public List<WrenSourceDto> Sources { get; set; } = [];
        public WrenPendingConfirmationDto? PendingConfirmation { get; set; }
        public WrenChecklistPhotoDto? ChecklistPhoto { get; set; }
        public WrenTenantMessageDraftDto? TenantMessageDraft { get; set; }
        public WrenResponseScopeDto? ResponseScope { get; set; }
    }

    public class WrenPendingConfirmationDto
    {
        public long Id { get; set; }
        public string ActionLabel { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
        public string Prompt { get; set; } = string.Empty;
        public string? ResultRoute { get; set; }
    }

    public class WrenConfirmationResultDto
    {
        public long Id { get; set; }
        public string ActionLabel { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? ResultRoute { get; set; }
    }
}
