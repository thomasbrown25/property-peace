using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Entitlements.Policy;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace brownstone_hub_api.Services.AICopilotService
{
    public partial class AICopilotService
    {
        private const string StoredDisplayValuesKey = "_verifiedDisplayValues";
        private const string LegacyWrenReplyMessage = "This older Wren answer may be incomplete or out of date. Ask the question again for a current answer.";
        private static readonly Regex LegacyPortfolioCount = new(@"\b\d[\d,]*\s+(?:units?|propert(?:y|ies))\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        private static readonly Regex LegacyOverdueAvailability = new(@"\b(?:can['’]t|cannot|couldn['’]t) determine which leases are overdue\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        private static readonly Regex LegacyMaintenanceHedge = new(@"\b\d+\s+of\s+\d+\s+matching\s+(?:maintenance\s+)?requests?\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        private static readonly Regex LegacyPaymentSlotPrompt = new(@"\bwhat\s+date\s+should\s+i\s+record\s+(?:the\s+)?payment\s+for\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        private static readonly Regex ConversationTitleWhitespace = new(@"\s+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

        public async Task<ServiceResponse<List<WrenConversationSummaryDto>>> ListConversationsAsync(
            long organizationId, long userId, bool includeArchived = false, CancellationToken cancellationToken = default)
        {
            var sensitiveValues = await LoadOrganizationSensitiveValuesAsync(organizationId, cancellationToken);
            var ownedConversations = _dataContext.WrenConversations
                .AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && x.UserId == userId)
                .Where(x => includeArchived || !x.IsArchived);
            var recentGeneralChatIds = ownedConversations.Where(x => x.PropertyId == null)
                .OrderByDescending(x => x.UpdatedAt).ThenByDescending(x => x.Id).Take(100).Select(x => x.Id);
            var conversations = await ownedConversations
                .Where(x => x.PropertyId != null || recentGeneralChatIds.Contains(x.Id))
                .OrderByDescending(x => x.UpdatedAt)
                .ThenByDescending(x => x.Id)
                .Select(x => new WrenConversationSummaryDto
                {
                    Id = x.Id,
                    PropertyId = x.PropertyId,
                    Title = x.Title,
                    CreatedAt = x.CreatedAt,
                    UpdatedAt = x.UpdatedAt,
                    IsArchived = x.IsArchived,
                    LastMessagePreview = x.Messages.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id)
                        .Select(m => m.ResponseJson != null && m.ResponseJson.Contains("\"" + MaintenanceReceiptKey + "\"")
                            ? "Maintenance reply"
                            : m.ResponseJson != null && (m.ResponseJson.Contains("\"" + OverdueRentReceiptKind + "\"") ||
                                m.ResponseJson.Contains("\"" + LegacyOverdueRentReceiptKind + "\"")) ? "Rent status reply"
                            : m.ResponseJson != null && m.ResponseJson.Contains("\"" + DashboardReadReceiptKind + "\"")
                                ? "Dashboard reply"
                            : m.ResponseJson != null && m.ResponseJson.Contains("\"" + FinancialReadReceiptKind + "\"")
                                ? "Financial reply" : m.Content).FirstOrDefault()
                })
                .ToListAsync(cancellationToken);

            var activeActionConversationIds = new HashSet<long>();
            var presentationPropertyScopes = new Dictionary<long, long?>();
            if (conversations.Count > 0)
            {
                var conversationIds = conversations.Select(conversation => conversation.Id).ToArray();
                var detailConversationIds = conversations.Where(conversation => NormalizeConversationTitle(conversation.Title) == "PROPERTY DETAILS")
                    .Select(conversation => conversation.Id).ToArray();
                if (detailConversationIds.Length > 0)
                {
                    // The first answer set this title. Later questions can use a different property.
                    var detailReceipts = await ownedConversations.Where(conversation => detailConversationIds.Contains(conversation.Id))
                        .Select(conversation => new
                        {
                            conversation.Id,
                            ResponseJson = conversation.Messages.Where(message => message.Role == "assistant")
                                .OrderBy(message => message.CreatedAt).ThenBy(message => message.Id)
                                .Select(message => message.ResponseJson).FirstOrDefault()
                        }).ToListAsync(cancellationToken);
                    foreach (var receipt in detailReceipts)
                        presentationPropertyScopes[receipt.Id] = ReadResponseMetadata(receipt.ResponseJson)?.ResponseScope?.PropertyId ??
                            ReadPropertyFocusReceipt(receipt.ResponseJson)?.PropertyId;
                }
                if (!includeArchived)
                {
                    var now = DateTime.UtcNow;
                    activeActionConversationIds = await _dataContext.WrenActionConfirmations
                        .AsNoTracking()
                        .Where(confirmation => conversationIds.Contains(confirmation.ConversationId) &&
                            confirmation.OrganizationId == organizationId && confirmation.UserId == userId &&
                            confirmation.Status == "pending" && confirmation.ExpiresAt > now)
                        .Select(confirmation => confirmation.ConversationId)
                        .ToHashSetAsync(cancellationToken);

                    // An older receipt must not resurrect a flow the user subsequently dismissed.
                    var latestAssistantReceipts = await ownedConversations.Where(conversation => conversationIds.Contains(conversation.Id))
                        .Select(conversation => new
                        {
                            conversation.Id,
                            ResponseJson = conversation.Messages.Where(message => message.Role == "assistant")
                                .OrderByDescending(message => message.CreatedAt).ThenByDescending(message => message.Id)
                                .Select(message => message.ResponseJson).FirstOrDefault()
                        }).ToListAsync(cancellationToken);
                    foreach (var receipt in latestAssistantReceipts)
                        if (HasLiveHistoryDraft(receipt.ResponseJson)) activeActionConversationIds.Add(receipt.Id);
                }
            }

            // Keep every conversation available by its direct ID and through the archived
            // history view, while showing only the newest entry for each title and scope in the
            // default sidebar. This avoids a long list of indistinguishable old chat topics
            // without using a title as authority to merge or resume an action flow.
            if (!includeArchived)
                conversations = conversations
                    .GroupBy(conversation => activeActionConversationIds.Contains(conversation.Id)
                        ? (SidebarPresentationScope(conversation, presentationPropertyScopes), NormalizeConversationTitle(conversation.Title), conversation.Id)
                        : (SidebarPresentationScope(conversation, presentationPropertyScopes), NormalizeConversationTitle(conversation.Title), 0L))
                    .Select(group => group.First())
                    .OrderByDescending(conversation => conversation.UpdatedAt).ThenByDescending(conversation => conversation.Id)
                    .ToList();

            var detailPropertyIds = conversations.Where(conversation => NormalizeConversationTitle(conversation.Title) == "PROPERTY DETAILS")
                .Select(conversation => SidebarPresentationScope(conversation, presentationPropertyScopes))
                .OfType<long>().Distinct().ToArray();
            var detailProperties = detailPropertyIds.Length > 0 &&
                (await AuthorizeWrenActionAsync(WrenActionTypes.ReadPortfolio, organizationId, userId, cancellationToken)).IsAvailable
                ? await ReadablePropertyViews(organizationId, null).Where(property => detailPropertyIds.Contains(property.Id))
                    .ToDictionaryAsync(property => property.Id, cancellationToken)
                : null;
            foreach (var conversation in conversations)
            {
                var title = WrenDataBoundary.Redact(conversation.Title,
                    WrenRedactionProfile.GeneratedOutput, sensitiveValues, WrenDataBoundary.MaxLabelLength).Text;
                var propertyLabel = SidebarPresentationScope(conversation, presentationPropertyScopes) is { } detailPropertyId
                    ? OverdueRentPropertyLabel(detailProperties?.GetValueOrDefault(detailPropertyId))
                    : null;
                conversation.Title = PresentSidebarConversationTitle(title, propertyLabel,
                    activeActionConversationIds.Contains(conversation.Id), conversation.Id);
                conversation.LastMessagePreview = WrenDataBoundary.Redact(conversation.LastMessagePreview,
                    WrenRedactionProfile.GeneratedOutput, sensitiveValues, 180).Text;
            }
            if (!includeArchived)
            {
                var duplicateTitles = conversations.GroupBy(conversation => NormalizeConversationTitle(conversation.Title))
                    .Where(group => group.Count() > 1).SelectMany(group => group);
                foreach (var conversation in duplicateTitles)
                    conversation.Title = AppendSidebarTitleSuffix(conversation.Title, $" · chat {conversation.Id}");
            }

            return ServiceResponse<List<WrenConversationSummaryDto>>.CreateSuccess(conversations);
        }

        public async Task<ServiceResponse<WrenConversationDto>> GetConversationAsync(
            long organizationId, long userId, long conversationId, CancellationToken cancellationToken = default)
        {
            var sensitiveValues = await LoadOrganizationSensitiveValuesAsync(organizationId, cancellationToken);
            var conversation = await _dataContext.WrenConversations
                .AsNoTracking()
                .Where(x => x.Id == conversationId && x.OrganizationId == organizationId && x.UserId == userId)
                .Select(x => new WrenConversationDto
                {
                    Id = x.Id,
                    PropertyId = x.PropertyId,
                    Title = x.Title,
                    CreatedAt = x.CreatedAt,
                    UpdatedAt = x.UpdatedAt,
                    IsArchived = x.IsArchived,
                    Messages = x.Messages.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).Select(m => new WrenStoredMessageDto
                    {
                        Id = m.Id,
                        Role = m.Role,
                        Content = m.Content,
                        CreatedAt = m.CreatedAt
                    }).ToList()
                })
                .SingleOrDefaultAsync(cancellationToken);

            if (conversation == null)
                return ServiceResponse<WrenConversationDto>.CreateError("Conversation not found.", statusCode: 404);

            var storedMetadata = await _dataContext.WrenMessages
                .AsNoTracking()
                .Where(m => m.ConversationId == conversationId &&
                    m.Conversation.OrganizationId == organizationId && m.Conversation.UserId == userId &&
                    m.ResponseJson != null)
                .Select(m => new { m.Id, m.ResponseJson })
                .ToListAsync(cancellationToken);
            var verifiedDisplaysByMessage = new Dictionary<long, string[]>();
            var metadataByMessage = storedMetadata.ToDictionary(stored => stored.Id, stored => stored.ResponseJson);
            var confirmations = await _dataContext.WrenActionConfirmations
                .AsNoTracking()
                .Where(x => x.ConversationId == conversationId &&
                    x.OrganizationId == organizationId && x.UserId == userId)
                .ToDictionaryAsync(x => x.Id, cancellationToken);
            var latestAssistantMessageId = conversation.Messages.LastOrDefault(message => message.Role == "assistant")?.Id;
            foreach (var message in conversation.Messages.Where(message => message.Role == "assistant" &&
                IsLegacyUnreliableWrenReply(message.Content, metadataByMessage.GetValueOrDefault(message.Id),
                    message.Id == latestAssistantMessageId && (HasLiveHistoryDraft(metadataByMessage.GetValueOrDefault(message.Id)) ||
                        HasActivePendingConfirmation(metadataByMessage.GetValueOrDefault(message.Id), confirmations)))))
                message.Content = LegacyWrenReplyMessage;

            var maintenanceEvidence = storedMetadata.ToDictionary(stored => stored.Id, stored => ReadMaintenanceAccess(stored.ResponseJson));
            // After a property switch, historical messages can refer to either property. Each
            // recorded request still needs to pass today's organization and user access checks.
            var historyPropertyId = storedMetadata.Any(stored => stored.ResponseJson == PropertyContextSwitchReceipt) ? null : conversation.PropertyId;
            var visibleMaintenance = await ReadVisibleMaintenanceAccessAsync(organizationId, userId, historyPropertyId,
                maintenanceEvidence.Values, cancellationToken);
            var maintenanceDisplayValues = await ReadMaintenanceDisplayValuesAsync(organizationId, userId, historyPropertyId,
                visibleMaintenance.RequestIds, cancellationToken);
            var canReadVendorHistory = await CanReadVendorHistoryAsync(organizationId, userId,
                storedMetadata.Select(stored => stored.ResponseJson), cancellationToken);
            var canReadFinancialHistory = await CanReadFinancialHistoryAsync(organizationId, userId,
                storedMetadata.Select(stored => stored.ResponseJson), cancellationToken);
            var canReadDashboardHistory = await CanReadDashboardHistoryAsync(organizationId, userId,
                storedMetadata.Select(stored => stored.ResponseJson), cancellationToken);
            var hasTenantDrafts = storedMetadata.Any(stored => ReadTenantMessageDraft(stored.ResponseJson) != null);
            var canReadTenantDrafts = !hasTenantDrafts || (await AuthorizeWrenActionAsync(
                WrenActionTypes.DraftLeaseOutreach, organizationId, userId, cancellationToken)).IsAvailable;
            var rentReceipts = storedMetadata.Select(stored => (stored.Id, Receipt: ReadOverdueRentReceipt(stored.ResponseJson)))
                .Where(stored => stored.Receipt != null).ToDictionary(stored => stored.Id, stored => stored.Receipt!);
            var canReadRentHistory = rentReceipts.Count == 0 || (await AuthorizeWrenActionAsync(
                WrenActionTypes.ReadRentPayments, organizationId, userId, cancellationToken)).IsAvailable;
            var rentPropertyIds = rentReceipts.Values.Select(receipt => receipt.PropertyId).OfType<long>().Distinct().ToArray();
            var rentProperties = canReadRentHistory && rentPropertyIds.Length > 0
                ? await ReadablePropertyViews(organizationId, null).Where(property => rentPropertyIds.Contains(property.Id))
                    .ToDictionaryAsync(property => property.Id, cancellationToken)
                : null;
            foreach (var stored in storedMetadata)
            {
                var message = conversation.Messages.Single(m => m.Id == stored.Id);
                if (!canReadRentHistory && rentReceipts.ContainsKey(stored.Id))
                {
                    message.Content = "This rent status is no longer available to you.";
                    continue;
                }
                if (!canReadTenantDrafts && ReadTenantMessageDraft(stored.ResponseJson) != null)
                {
                    message.Content = "This tenant message draft is no longer available to you.";
                    continue;
                }
                if (!canReadVendorHistory && IsVendorReadReceipt(stored.ResponseJson))
                {
                    message.Content = "Vendor details are no longer available to you.";
                    continue;
                }
                if (!canReadFinancialHistory && IsFinancialReadReceipt(stored.ResponseJson))
                {
                    message.Content = "Financial details are no longer available to you.";
                    continue;
                }
                if (!canReadDashboardHistory && IsDashboardReadReceipt(stored.ResponseJson))
                {
                    message.Content = "Dashboard details are no longer available to you.";
                    continue;
                }
                if (!HasMaintenanceAccess(maintenanceEvidence[stored.Id], visibleMaintenance))
                {
                    message.Content = MaintenanceDetailsUnavailable;
                    continue;
                }
                if (message.Content == LegacyWrenReplyMessage) continue;
                ApplyResponseMetadata(message, stored.ResponseJson);
                verifiedDisplaysByMessage[stored.Id] = ReadStoredDisplayValues(stored.ResponseJson);
            }

            var draftDisplays = await ReadMaintenanceDraftDisplaysAsync(organizationId, userId, conversation.PropertyId,
                confirmations.Values, cancellationToken);
            var confirmationRoutes = await ReadMaintenanceConfirmationRoutesAsync(confirmations.Values, organizationId, userId,
                cancellationToken);
            string? detailPropertyLabel = null;
            if (NormalizeConversationTitle(conversation.Title) == "PROPERTY DETAILS")
            {
                var firstAssistant = conversation.Messages.FirstOrDefault(message => message.Role == "assistant");
                var detailReceipt = firstAssistant != null ? metadataByMessage.GetValueOrDefault(firstAssistant.Id) : null;
                var detailPropertyId = ReadResponseMetadata(detailReceipt)?.ResponseScope?.PropertyId ??
                    ReadPropertyFocusReceipt(detailReceipt)?.PropertyId ?? conversation.PropertyId;
                if (detailPropertyId.HasValue &&
                    (await AuthorizeWrenActionAsync(WrenActionTypes.ReadPortfolio, organizationId, userId, cancellationToken)).IsAvailable)
                {
                    var detail = await ReadablePropertyViews(organizationId, detailPropertyId).SingleOrDefaultAsync(cancellationToken);
                    detailPropertyLabel = OverdueRentPropertyLabel(detail);
                }
            }
            conversation.Title = PresentConversationTitle(WrenDataBoundary.Redact(conversation.Title,
                WrenRedactionProfile.GeneratedOutput, sensitiveValues, WrenDataBoundary.MaxLabelLength).Text, detailPropertyLabel);
            foreach (var message in conversation.Messages)
            {
                IEnumerable<string?> allowedDisplayValues = verifiedDisplaysByMessage.GetValueOrDefault(message.Id) ?? [];
                if (maintenanceEvidence.GetValueOrDefault(message.Id) != null)
                    allowedDisplayValues = allowedDisplayValues.Concat(maintenanceDisplayValues);
                if (message.Role == "assistant" && rentReceipts.GetValueOrDefault(message.Id)?.PropertyId is { } rentPropertyId &&
                    OverdueRentPropertyLabel(rentProperties?.GetValueOrDefault(rentPropertyId)) is { } rentPropertyLabel)
                    allowedDisplayValues = allowedDisplayValues.Append(rentPropertyLabel);
                if (message.TenantMessageDraft is { } tenantDraft)
                    allowedDisplayValues = allowedDisplayValues.Append(tenantDraft.RecipientName);
                if (message.PendingConfirmation is { } draft && draftDisplays.TryGetValue(draft.Id, out var display))
                {
                    foreach (var item in message.Items)
                    {
                        if (item.Title == "Property") item.Detail = display.Property;
                        if (item.Title == "Unit") item.Detail = display.Unit;
                    }
                    allowedDisplayValues = allowedDisplayValues.Concat([display.Property, display.Unit]);
                }
                SanitizeStoredMessage(message, sensitiveValues, allowedDisplayValues);
                if (message.PendingConfirmation is not { } pending) continue;
                if (!confirmations.TryGetValue(pending.Id, out var current))
                {
                    message.PendingConfirmation = null;
                    continue;
                }
                pending.Status = current.Status;
                pending.ResultRoute = confirmationRoutes.GetValueOrDefault(current.Id);
                if (current.ActionType == WrenActionTypes.SendTenantMessage && current.Status != "pending" &&
                    current.ResolutionMessage is { } sendOutcome)
                    message.Content = ToConfirmationResult(current, sendOutcome, sensitiveValues).Message;
            }

            return ServiceResponse<WrenConversationDto>.CreateSuccess(conversation);
        }

        private static bool IsLegacyUnreliableWrenReply(string content, string? json, bool hasLiveActionState = false) =>
            content.Contains("I couldn't generate a complete answer right now.", StringComparison.Ordinal) ||
            HasLegacyWrenIdentity(content) ||
            (!HasCurrentHistoryReceipt(json) && (HasLegacyUnavailableReply(content) || IsLegacySnapshotReply(content, json))) ||
            LegacyMaintenanceHedge.IsMatch(content) ||
            (!hasLiveActionState && LegacyPaymentSlotPrompt.IsMatch(content)) ||
            (json?.Contains(StoredDisplayValuesKey, StringComparison.Ordinal) != true &&
                (HasUnrecoverableName(content) || HasUnrecoverableName(json))) ||
            (json?.Contains(OverdueRentReceiptKind, StringComparison.Ordinal) != true &&
                content.Contains("No—none of your active leases have overdue rent right now.", StringComparison.Ordinal));

        private static bool HasCurrentHistoryReceipt(string? json) =>
            json?.Contains($"\"{WrenHistoryReplyVersionKey}\":{WrenHistoryReplyVersion}", StringComparison.Ordinal) == true;

        private static bool HasLiveHistoryDraft(string? json) =>
            ReadMaintenanceDraft(json) != null ||
            ReadPaymentDraft(json) != null ||
            ReadChecklistConditionDraft(json) != null ||
            ReadExpenseListingDraft(json) != null ||
            ReadLeasePropertyDraft(json) != null ||
            ReadTenantMessageDraft(json) != null ||
            ReadContextualRecordDraft(json) != null;

        private static bool HasActivePendingConfirmation(string? json,
            IReadOnlyDictionary<long, WrenActionConfirmation> confirmations)
        {
            var confirmationId = ReadResponseMetadata(json)?.PendingConfirmation?.Id;
            return confirmationId.HasValue && confirmations.TryGetValue(confirmationId.Value, out var confirmation) &&
                confirmation.Status == "pending" && confirmation.ExpiresAt > DateTime.UtcNow;
        }

        private static string NormalizeConversationTitle(string? title) =>
            ConversationTitleWhitespace.Replace(PresentConversationTitle(title).TrimEnd('.', '?', '!'), " ").ToUpperInvariant();

        private static string PresentConversationTitle(string? title, string? propertyLabel = null)
        {
            var text = ConversationTitleWhitespace.Replace((title ?? string.Empty).Trim(), " ");
            if (HasUnrecoverableName(text))
                return RecordExpenseIntent.IsMatch(text) ? "Record expense" : "Wren chat";

            return text.TrimEnd('.', '?', '!').ToUpperInvariant() switch
            {
                "PORTFOLIO SUMMARY" or "PROPERTY PORTFOLIO OVERVIEW" or "PORTFOLIO OVERVIEW" => "Portfolio summary",
                "LEASE RENEWALS" or "UPCOMING LEASE RENEWALS" or "UPCOMING LEASE EXPIRATIONS" => "Upcoming lease expirations",
                "LEASE RENEWAL" or "RENEW LEASE" or "LEASE RENEWAL REQUEST" => "Lease renewal request",
                "PROPERTY DETAILS" when propertyLabel != null => BuildConversationTitle($"Property details · {propertyLabel}"),
                _ => text
            };
        }

        private static string PresentSidebarConversationTitle(string? title, string? propertyLabel,
            bool hasLiveAction, long conversationId)
        {
            var presentation = PresentConversationTitle(title, propertyLabel);
            if (propertyLabel == null && string.Equals(presentation, "Property details", StringComparison.OrdinalIgnoreCase))
                presentation = "Property details · previous context";
            return hasLiveAction ? AppendSidebarTitleSuffix(presentation, $" · draft {conversationId}") : presentation;
        }

        private static string AppendSidebarTitleSuffix(string title, string suffix)
        {
            var prefixLimit = 80 - suffix.Length;
            var prefix = title.Length <= prefixLimit ? title : title[..(prefixLimit - 1)] + "…";
            return prefix + suffix;
        }

        private static long? SidebarPresentationScope(WrenConversationSummaryDto conversation,
            IReadOnlyDictionary<long, long?> presentationPropertyScopes) =>
            NormalizeConversationTitle(conversation.Title) == "PROPERTY DETAILS"
                ? presentationPropertyScopes.GetValueOrDefault(conversation.Id) ?? conversation.PropertyId
                : conversation.PropertyId;

        private static bool IsLegacySnapshotReply(string content, string? json)
        {
            if (json != null && (json.Contains(LegacyOverdueRentReceiptKind, StringComparison.Ordinal) ||
                json.Contains(OverdueRentReceiptKind, StringComparison.Ordinal) ||
                json.Contains(DashboardReadReceiptKind, StringComparison.Ordinal) ||
                json.Contains(FinancialReadReceiptKind, StringComparison.Ordinal) ||
                json.Contains("\"Kind\":\"portfolio\"", StringComparison.Ordinal) ||
                json.Contains("\"kind\":\"portfolio\"", StringComparison.Ordinal))) return true;

            // Older model answers did not always carry source metadata. An inventory count or a
            // dollar figure tied to rent, finances, deposits, or the portfolio is a snapshot too.
            if (LegacyPortfolioCount.IsMatch(content)) return true;
            return content.Contains('$') &&
                (content.Contains("rent", StringComparison.OrdinalIgnoreCase) ||
                 content.Contains("income", StringComparison.OrdinalIgnoreCase) ||
                 content.Contains("expense", StringComparison.OrdinalIgnoreCase) ||
                 content.Contains("deposit", StringComparison.OrdinalIgnoreCase) ||
                 content.Contains("portfolio", StringComparison.OrdinalIgnoreCase) ||
                 content.Contains("unit", StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasLegacyUnavailableReply(string content) =>
            content.Contains("rent collection is unavailable", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("not available yet", StringComparison.OrdinalIgnoreCase) ||
            LegacyOverdueAvailability.IsMatch(content) ||
            content.Contains("can't access", StringComparison.OrdinalIgnoreCase) &&
                content.Contains("Wren AI", StringComparison.OrdinalIgnoreCase);

        // Percy can be a real tenant name. Only replace the old assistant identity, never an
        // ordinary record that happens to mention a person named Percy.
        private static bool HasLegacyWrenIdentity(string content) =>
            content.Contains("I'm Percy", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("I am Percy", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("Percy AI", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("as Percy", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("in Percy right now", StringComparison.OrdinalIgnoreCase);

        private static bool HasUnrecoverableName(string? content) => content != null &&
            (content.Contains("[ADDRESS]", StringComparison.Ordinal) || content.Contains("[PERSON]", StringComparison.Ordinal));

        private static string[] ReadStoredDisplayValues(string? json)
        {
            if (string.IsNullOrEmpty(json) || !json.Contains(StoredDisplayValuesKey, StringComparison.Ordinal)) return [];
            try
            {
                using var document = JsonDocument.Parse(json);
                return document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty(StoredDisplayValuesKey, out var values) && values.ValueKind == JsonValueKind.Array
                    ? values.Deserialize<string[]>() ?? [] : [];
            }
            catch (JsonException) { return []; }
        }

        private static bool IsVendorReadReceipt(string? responseJson) =>
            responseJson?.Contains($"\"_serverReceiptKind\":\"{VendorReadReceiptKind}\"", StringComparison.Ordinal) == true;

        private static bool IsFinancialReadReceipt(string? responseJson) =>
            responseJson?.Contains($"\"_serverReceiptKind\":\"{FinancialReadReceiptKind}\"", StringComparison.Ordinal) == true;

        private async Task<bool> CanReadVendorHistoryAsync(long organizationId, long userId,
            IEnumerable<string?> responseJson, CancellationToken cancellationToken) =>
            !responseJson.Any(IsVendorReadReceipt) ||
            (await AuthorizeWrenActionAsync(WrenActionTypes.ReadVendors, organizationId, userId, cancellationToken)).IsAvailable;

        private async Task<bool> CanReadFinancialHistoryAsync(long organizationId, long userId,
            IEnumerable<string?> responseJson, CancellationToken cancellationToken) =>
            !responseJson.Any(IsFinancialReadReceipt) ||
            (await AuthorizeWrenActionAsync(WrenActionTypes.ReadFinances, organizationId, userId, cancellationToken)).IsAvailable;

        public async Task<ServiceResponse<bool>> ArchiveConversationAsync(
            long organizationId, long userId, long conversationId, CancellationToken cancellationToken = default)
        {
            var conversation = await _dataContext.WrenConversations
                .SingleOrDefaultAsync(x => x.Id == conversationId && x.OrganizationId == organizationId && x.UserId == userId, cancellationToken);
            if (conversation == null)
                return ServiceResponse<bool>.CreateError("Conversation not found.", statusCode: 404);

            if (!conversation.IsArchived)
            {
                conversation.IsArchived = true;
                conversation.ArchivedAt = DateTime.UtcNow;
                await _dataContext.SaveChangesAsync(cancellationToken);
            }

            return ServiceResponse<bool>.CreateSuccess(true, "Conversation archived.");
        }

        public async Task<ServiceResponse<bool>> DeleteConversationAsync(
            long organizationId, long userId, long conversationId, CancellationToken cancellationToken = default)
        {
            var conversation = await _dataContext.WrenConversations
                .SingleOrDefaultAsync(x => x.Id == conversationId && x.OrganizationId == organizationId && x.UserId == userId, cancellationToken);
            if (conversation == null)
                return ServiceResponse<bool>.CreateError("Conversation not found.", statusCode: 404);

            var confirmationIds = await _dataContext.WrenActionConfirmations
                .Where(x => x.ConversationId == conversationId && x.OrganizationId == organizationId && x.UserId == userId)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);

            var auditRecords = await _dataContext.WrenAuditRecords
                .Where(x => x.OrganizationId == organizationId && x.UserId == userId &&
                    (x.ConversationId == conversationId || (x.ConfirmationId.HasValue && confirmationIds.Contains(x.ConfirmationId.Value))))
                .ToListAsync(cancellationToken);
            var chatOperations = await _dataContext.WrenChatOperations
                .Where(x => x.ConversationId == conversationId && x.OrganizationId == organizationId && x.UserId == userId)
                .ToListAsync(cancellationToken);

            _dataContext.WrenAuditRecords.RemoveRange(auditRecords);
            _dataContext.WrenChatOperations.RemoveRange(chatOperations);
            _dataContext.WrenConversations.Remove(conversation);
            await _dataContext.SaveChangesAsync(cancellationToken);

            return ServiceResponse<bool>.CreateSuccess(true, "Conversation deleted.");
        }

        public Task<ServiceResponse<WrenConfirmationResultDto>> DeclineConfirmationAsync(
            long organizationId, long userId, long confirmationId, CancellationToken cancellationToken = default) =>
            ResolveConfirmationAsync(organizationId, userId, confirmationId, confirm: false, cancellationToken);

        public Task<ServiceResponse<WrenConfirmationResultDto>> ConfirmActionAsync(
            long organizationId, long userId, long confirmationId, CancellationToken cancellationToken = default) =>
            ResolveConfirmationAsync(organizationId, userId, confirmationId, confirm: true, cancellationToken);

        private async Task<ServiceResponse<WrenConfirmationResultDto>> ResolveConfirmationAsync(
            long organizationId, long userId, long confirmationId, bool confirm, CancellationToken cancellationToken)
        {
            var confirmation = await _dataContext.WrenActionConfirmations
                .SingleOrDefaultAsync(x => x.Id == confirmationId && x.OrganizationId == organizationId && x.UserId == userId, cancellationToken);
            if (confirmation == null)
                return ServiceResponse<WrenConfirmationResultDto>.CreateError("Confirmation not found.", statusCode: 404);

            var sensitiveValues = await LoadOrganizationSensitiveValuesAsync(organizationId, cancellationToken);

            if (confirmation.Status != "pending")
            {
                await PersistConfirmationReplayAuditAsync(confirmation, organizationId, userId, cancellationToken);
                return ServiceResponse<WrenConfirmationResultDto>.CreateSuccess(await BuildConfirmationResultAsync(confirmation,
                    confirmation.ResolutionMessage ?? "This request has already been resolved.", sensitiveValues, cancellationToken));
            }

            if (confirmation.ActionType == WrenActionTypes.SendTenantMessage)
                return await ResolveTenantMessageAsync(confirmation, confirm, sensitiveValues, cancellationToken);

            var authorization = await AuthorizeWrenActionAsync(
                confirmation.ActionType, organizationId, userId, cancellationToken);
            var now = DateTime.UtcNow;
            string outcome;
            string message;
            if (!authorization.Action.IsKnown)
            {
                confirmation.Status = "denied";
                outcome = "rejected";
                message = "No action was run because this stored action is not supported.";
            }
            else if (!authorization.IsAuthorized)
            {
                confirmation.Status = "denied";
                outcome = "denied";
                message = "No action was run because current organization authority does not allow it.";
            }
            else if (!authorization.Action.ExecutionEnabled)
            {
                confirmation.Status = "failed";
                outcome = "unavailable";
                message = WrenActionErrorCodes.Unavailable;
            }
            else if (confirmation.ExpiresAt <= now)
            {
                confirmation.Status = "expired";
                outcome = "expired";
                message = "This confirmation expired without running the action.";
            }
            else if (!confirm)
            {
                confirmation.Status = "declined";
                outcome = "declined";
                message = "The action was declined and was not run.";
            }
            else if (MaintenanceConfirmationOperation(confirmation.ActionType) is { } operation &&
                authorization.Action.ConfirmationRequired && _maintenanceCommands != null && _maintenanceApi != null)
            {
                return await ConfirmMaintenanceActionAsync(confirmation, operation, sensitiveValues, cancellationToken);
            }
            else if (PropertyConfirmationOperation(confirmation.ActionType) is { } propertyOperation &&
                authorization.Action.ConfirmationRequired && _maintenanceCommands != null)
            {
                return await ConfirmPropertyActionAsync(confirmation, propertyOperation, sensitiveValues, cancellationToken);
            }
            else if (PaymentConfirmationOperation(confirmation.ActionType) is { } paymentOperation &&
                authorization.Action.ConfirmationRequired && _maintenanceCommands != null && _paymentService != null)
            {
                return await ConfirmWrenMutationAsync(confirmation, paymentOperation, ExecutePaymentMutationAsync, sensitiveValues, cancellationToken);
            }
            else if (ExpenseListingOperation(confirmation.ActionType) is { } expenseListingOperation &&
                authorization.Action.ConfirmationRequired && _maintenanceCommands != null)
            {
                return await ConfirmWrenMutationAsync(confirmation, expenseListingOperation, ExecuteExpenseListingMutationAsync, sensitiveValues, cancellationToken);
            }
            else if (LeasePropertyConfirmationOperation(confirmation.ActionType) is { } leasePropertyOperation &&
                authorization.Action.ConfirmationRequired && _maintenanceCommands != null)
            {
                return await ConfirmWrenMutationAsync(confirmation, leasePropertyOperation, ExecuteLeasePropertyMutationAsync, sensitiveValues, cancellationToken);
            }
            else
            {
                // Only explicitly bound actions may execute from a persisted confirmation.
                confirmation.Status = "failed";
                outcome = "no_executor";
                message = WrenActionErrorCodes.Unavailable;
            }

            confirmation.ResolvedAt = now;
            confirmation.ResolutionMessage = message;
            _dataContext.WrenAuditRecords.Add(new WrenAuditRecord
            {
                OrganizationId = organizationId,
                UserId = userId,
                ConversationId = confirmation.ConversationId,
                ConfirmationId = confirmation.Id,
                EventKey = $"confirmation-terminal:{confirmation.Id}",
                EventType = confirm ? "confirmation_confirmed" : "confirmation_declined",
                Outcome = outcome,
                Detail = WrenDataBoundary.Redact(message, WrenRedactionProfile.Audit).Text,
                CreatedAt = now
            });

            try
            {
                await _dataContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // A row-version loss or the terminal audit's unique key can arbitrate simultaneous
                // resolution attempts. Only convert it to replay when another request is durably terminal.
                _dataContext.ChangeTracker.Clear();
                var current = await _dataContext.WrenActionConfirmations.AsNoTracking()
                    .SingleAsync(x => x.Id == confirmationId && x.OrganizationId == organizationId && x.UserId == userId, cancellationToken);
                if (current.Status == "pending") throw;
                await PersistConfirmationReplayAuditAsync(current, organizationId, userId, cancellationToken);
                return ServiceResponse<WrenConfirmationResultDto>.CreateSuccess(await BuildConfirmationResultAsync(current,
                    current.ResolutionMessage ?? "This request was resolved by another request.", sensitiveValues, cancellationToken));
            }

            return ServiceResponse<WrenConfirmationResultDto>.CreateSuccess(ToConfirmationResult(confirmation, message,
                sensitiveValues));
        }

        private async Task PersistConfirmationReplayAuditAsync(WrenActionConfirmation confirmation,
            long organizationId, long userId, CancellationToken cancellationToken)
        {
            _dataContext.WrenAuditRecords.Add(new WrenAuditRecord
            {
                OrganizationId = organizationId,
                UserId = userId,
                ConversationId = confirmation.ConversationId,
                ConfirmationId = confirmation.Id,
                EventKey = $"confirmation-replay:{confirmation.Id}:{Guid.NewGuid():N}",
                EventType = "confirmation_replay",
                Outcome = "already_resolved",
                Detail = "confirmation replay attempt; payload=redacted",
                CreatedAt = DateTime.UtcNow
            });
            await _dataContext.SaveChangesAsync(cancellationToken);
        }

        private async Task<WrenActionAuthorization> AuthorizeWrenActionAsync(
            string? actionType, long organizationId, long userId, CancellationToken cancellationToken)
        {
            var (organization, membership) = await ReadWrenAuthorityAsync(organizationId, userId, cancellationToken);
            return WrenActionPolicy.Authorize(actionType, organization, membership);
        }

        private async Task<(OrganizationAuthorityFacts Organization, OrganizationMembershipFacts Membership)> ReadWrenAuthorityAsync(
            long organizationId, long userId, CancellationToken cancellationToken)
        {
            var organization = await _dataContext.Organizations
                .AsNoTracking()
                .Where(x => x.Id == organizationId)
                .Select(x => new OrganizationAuthorityFacts(x.Id, true, x.IsActive, x.IsDeleted))
                .SingleOrDefaultAsync(cancellationToken)
                ?? new OrganizationAuthorityFacts(organizationId, false, false, false);

            var member = await _dataContext.OrganizationMembers
                .AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && x.UserId == userId)
                .Select(x => new
                {
                    x.OrganizationId,
                    x.IsActive,
                    x.Role,
                    x.CanManageProperties,
                    x.CanManageTenants,
                    x.CanManageLeases,
                    x.CanManageMaintenance,
                    x.CanManageBilling,
                    x.CanManageMembers
                })
                .SingleOrDefaultAsync(cancellationToken);

            var membership = member is null
                ? new OrganizationMembershipFacts(
                    organizationId, MembershipState.Missing, null, null, Array.Empty<OrganizationPermission>())
                : new OrganizationMembershipFacts(
                    member.OrganizationId,
                    member.IsActive ? MembershipState.Active : MembershipState.Inactive,
                    ParseWrenRole(member.Role),
                    member.Role,
                    WrenPermissions(
                        member.CanManageProperties,
                        member.CanManageTenants,
                        member.CanManageLeases,
                        member.CanManageMaintenance,
                        member.CanManageBilling,
                        member.CanManageMembers));

            return (organization, membership);
        }

        private static OrganizationRole? ParseWrenRole(string? role) =>
            Enum.TryParse<OrganizationRole>(role, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : null;

        private static IReadOnlyCollection<OrganizationPermission> WrenPermissions(
            bool properties, bool tenants, bool leases, bool maintenance, bool billing, bool members)
        {
            var permissions = new List<OrganizationPermission>(6);
            if (properties) permissions.Add(OrganizationPermission.ManageProperties);
            if (tenants) permissions.Add(OrganizationPermission.ManageTenants);
            if (leases) permissions.Add(OrganizationPermission.ManageLeases);
            if (maintenance) permissions.Add(OrganizationPermission.ManageMaintenance);
            if (billing) permissions.Add(OrganizationPermission.ManageBilling);
            if (members) permissions.Add(OrganizationPermission.ManageMembers);
            return permissions;
        }

        private static WrenConfirmationResultDto ToConfirmationResult(
            WrenActionConfirmation confirmation, string message, IEnumerable<string?> exactSensitiveValues)
        {
            string Safe(string? value, int length) => WrenDataBoundary.Redact(value,
                WrenRedactionProfile.GeneratedOutput, exactSensitiveValues, length).Text;
            return new WrenConfirmationResultDto
            {
                Id = confirmation.Id,
                ActionLabel = Safe(confirmation.FriendlyLabel, WrenDataBoundary.MaxLabelLength),
                Status = Safe(confirmation.Status, WrenDataBoundary.MaxLabelLength),
                Message = Safe(message, WrenDataBoundary.MaxStatusLength)
            };
        }

        private static void ApplyResponseMetadata(WrenStoredMessageDto target, string? json)
        {
            var response = ReadResponseMetadata(json);
            if (response == null) return;
            target.FollowUpQuestion = response.FollowUpQuestion;
            target.ActivityLabel = response.ActivityLabel;
            target.ActivityStatus = response.ActivityStatus;
            target.Metrics = response.Metrics;
            target.Items = response.Items;
            target.Sources = response.Sources;
            target.PendingConfirmation = response.PendingConfirmation;
            target.ChecklistPhoto = response.ChecklistPhoto;
            target.TenantMessageDraft = response.TenantMessageDraft;
            target.ResponseScope = response.ResponseScope;
        }

        private static WrenChatResponseDto? ReadResponseMetadata(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonSerializer.Deserialize<WrenChatResponseDto>(json);
            }
            catch (JsonException)
            {
                // Content remains available if old metadata cannot be read.
                return null;
            }
        }

        private static void SanitizeStoredMessage(WrenStoredMessageDto target, IEnumerable<string?> exactSensitiveValues,
            IEnumerable<string?>? exactAllowedDisplayValues)
        {
            var response = new WrenChatResponseDto
            {
                Content = target.Content,
                FollowUpQuestion = target.FollowUpQuestion,
                ActivityLabel = target.ActivityLabel,
                ActivityStatus = target.ActivityStatus,
                Metrics = target.Metrics,
                Items = target.Items,
                Sources = target.Sources,
                PendingConfirmation = target.PendingConfirmation
            };
            WrenDataBoundary.SanitizeResponse(response, exactSensitiveValues, exactAllowedDisplayValues);
            if (target.TenantMessageDraft is { } draft)
            {
                var editable = new WrenChatResponseDto { Content = draft.Message };
                WrenDataBoundary.SanitizeResponse(editable, exactSensitiveValues, exactAllowedDisplayValues);
                target.TenantMessageDraft = draft with { Message = editable.Content };
            }
            target.Content = response.Content;
            target.FollowUpQuestion = response.FollowUpQuestion;
            target.ActivityLabel = response.ActivityLabel;
            target.ActivityStatus = response.ActivityStatus;
            target.Metrics = response.Metrics;
            target.Items = response.Items;
            target.Sources = response.Sources;
            target.PendingConfirmation = response.PendingConfirmation;
        }

        private async Task<List<string?>> LoadOrganizationSensitiveValuesAsync(
            long organizationId, CancellationToken cancellationToken)
        {
            var properties = await _dataContext.Properties.AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && !x.IsDeleted)
                .OrderBy(x => x.Id)
                .Take(60)
                .Select(x => new { x.Name, x.StreetAddress, x.City, x.State, x.ZipCode })
                .ToListAsync(cancellationToken);
            var unitAddresses = await _dataContext.Units.AsNoTracking()
                .Where(x => x.Property.OrganizationId == organizationId && !x.Property.IsDeleted)
                .OrderBy(x => x.Id)
                .Take(80)
                .Select(x => new { x.Name, x.Property.StreetAddress })
                .ToListAsync(cancellationToken);
            var tenants = await _dataContext.Tenants.AsNoTracking()
                .Where(x => x.OrganizationId == organizationId && !x.IsDeleted)
                .OrderBy(x => x.Id)
                .Take(140)
                .Select(x => new { x.Firstname, x.Lastname })
                .ToListAsync(cancellationToken);
            var applicants = await _dataContext.RentalApplications.AsNoTracking()
                .Where(x => x.OrganizationId == organizationId)
                .OrderBy(x => x.Id)
                .Take(100)
                .Select(x => new { x.FirstName, x.LastName, x.CurrentAddress })
                .ToListAsync(cancellationToken);

            var values = new List<string?>();
            foreach (var property in properties)
            {
                values.Add(property.Name);
                values.Add(property.StreetAddress);
                values.Add(string.Join(", ", new[] { property.StreetAddress, property.City, property.State, property.ZipCode }
                    .Where(x => !string.IsNullOrWhiteSpace(x))));
            }
            values.AddRange(unitAddresses.Select(x =>
                string.IsNullOrWhiteSpace(x.Name) ? x.StreetAddress : $"{x.StreetAddress}, Unit {x.Name}"));
            values.AddRange(tenants.Select(x => $"{x.Firstname} {x.Lastname}".Trim()));
            values.AddRange(applicants.Select(x => $"{x.FirstName} {x.LastName}".Trim()));
            values.AddRange(applicants.Select(x => x.CurrentAddress));
            return WrenDataBoundary.BuildBoundedSensitiveValues(values);
        }

        private static string? Truncate(string? value, int length) =>
            string.IsNullOrEmpty(value) || value.Length <= length ? value : value[..length] + "…";
    }
}
