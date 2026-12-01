using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string ContextualRecordDraftKey = "_contextualRecord";
    private sealed record ContextualChecklistRow(long Id, long PropertyId, long? UnitId, DateTime CreatedAt, string Route, string? Detail);
    private sealed record WrenContextualRecordChoice(long Id, string Label, string Route, string SourceKind, string? Detail);
    private sealed record WrenContextualRecordDraft(string Kind, long? PropertyId, ETenantDocumentType? ChecklistType,
        IReadOnlyList<WrenContextualRecordChoice>? Choices = null, string RouteSuffix = "");
    private sealed record ContextualRecordResolution(WrenChatResponseDto Response, WrenContextualRecordDraft? Draft);

    // This deliberately accepts only a singular record after a view/navigation phrase.  Mutations,
    // broad list requests, and free-form questions continue through their dedicated handlers.
    private static readonly Regex ContextualRecordReference = new(
        @"^\s*(?:(?:the|this|that|my|our)\s+)?(?:(?<recent>most\s+recent(?:ly)?|latest|newest|last)\s+)?(?:created\s+)?(?<kind>lease|(?:rental\s+)?listing|(?:rental\s+)?application|(?:condition\s+report|(?:move[-\s]?(?:in|out)\s+)?checklist)|expense)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ContextualRecordTail = new(
        @"^(?:['’]s)?\s*(?:(?:we\s+created|that\s+was\s+created|created)\s*)?(?:(?:for|at|on|in|of|from)\s+(?<scope>.+?))?(?:\s+(?:terms?|pricing|photos?|pictures?|images?|amenities|features|application|screening|settings?|configuration|edit|setup|set\s*up))?[.!?\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex CurrentPropertyAlias = new(
        @"^\s*(?:(?:this|that|the|my|our)\s+(?:current\s+)?(?:property|house|rental|workspace|portfolio)|here|all\s+(?:(?:my|our|the)\s+)?properties)[.!?\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ContextualRecordEditIntent = new(
        @"^\s*(?:(?:can|could|would|will)\s+(?:you|we)\s+|let['’]?s\s+)?(?:edit|update|configure)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ContextualLatestSelection = new(
        @"^\s*(?:yes(?:\s+please)?|(?:the\s+)?(?:most\s+)?(?:recent|latest|newest|last)(?:\s+one)?)\s*[.!?]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // Chat persists this receipt with the assistant response that asked the user to choose a
    // record. The next turn can safely complete a terse spoken answer such as “latest one”.
    // Kept server-only; it is never model-provided navigation or an authorization bypass.
    private static WrenContextualRecordDraft? ReadContextualRecordDraft(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty(ContextualRecordDraftKey, out var draft)) return null;
            return System.Text.Json.JsonSerializer.Deserialize<WrenContextualRecordDraft>(draft.GetRawText());
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private async Task<ContextualRecordResolution?> TryResolveContextualRecordViewWithDraftAsync(
        WrenConversation conversation, long? contextPropertyId, string input, WrenContextualRecordDraft? previousDraft,
        CancellationToken cancellationToken, long? contextListingId = null, long? contextLeaseId = null)
    {
        if (previousDraft != null && ContextualLatestSelection.IsMatch(input))
        {
            var requiredAction = previousDraft.Kind is "lease" or "application"
                ? WrenActionTypes.ReadLeasesApplications : WrenActionTypes.ReadPortfolio;
            if (!(await AuthorizeWrenActionAsync(requiredAction, conversation.OrganizationId, conversation.UserId, cancellationToken)).IsAvailable)
                return null;
            var response = await ResolveContextualRecordAsync(conversation.OrganizationId, previousDraft.PropertyId,
                previousDraft.Kind, recent: true, previousDraft.ChecklistType, cancellationToken, previousDraft.RouteSuffix);
            return new(response, null);
        }
        if (previousDraft?.Choices is { Count: > 0 })
        {
            var selected = previousDraft.Choices.Where(choice => ContextualChoiceMatches(input, choice.Label)).Take(2).ToList();
            if (selected.Count == 1)
            {
                var choice = selected[0];
                if (!await CanNavigateToContextualChoiceAsync(conversation, previousDraft, choice.Id, cancellationToken))
                    return new(new() { Content = "That record is no longer available in this workspace. Ask me to look it up again." }, null);
                return new(new WrenChatResponseDto
                {
                    Content = $"Opening {choice.Label}.", ConversationTitle = "Record details",
                    Navigation = new WrenNavigationDto { Route = choice.Route + previousDraft.RouteSuffix, Explicit = true },
                    Sources = [BuildSource(choice.SourceKind, DateTime.UtcNow)], VoiceDisplayValues = [choice.Label, choice.Detail]
                }, null);
            }
        }

        var responseFromRequest = await TryResolveContextualRecordViewAsync(conversation, contextPropertyId, input, cancellationToken,
            contextListingId, contextLeaseId);
        if (responseFromRequest == null) return null;

        // Only store a pending selection after the resolver has proved there are multiple
        // authorized records in the requested scope.
        var navigationIntent = ViewNavigationIntent.Match(input);
        if (!navigationIntent.Success) navigationIntent = ContextualRecordEditIntent.Match(input);
        var subject = navigationIntent.Success ? input[navigationIntent.Length..] : string.Empty;
        var reference = ContextualRecordReference.Match(subject);
        var kind = reference.Success ? NormalizeContextualRecordKind(reference.Groups["kind"].Value) : null;
        if (kind == null || !responseFromRequest.Content.StartsWith("There’s more than one", StringComparison.Ordinal))
            return new(responseFromRequest, null);

        var mention = await FindNamedPropertyMentionAsync(conversation.OrganizationId, null, input, cancellationToken);
        var focus = await ResolvePropertyReadFocusAsync(conversation, contextPropertyId, AsksAboutPortfolio(input), cancellationToken, mention);
        var draft = focus.Error == null
            ? await BuildContextualRecordDraftAsync(conversation.OrganizationId, kind, focus.Focus?.PropertyId,
                GetContextualChecklistType(reference.Groups["kind"].Value), cancellationToken, ContextualRecordRouteSuffix(kind, input))
            : null;
        return new(responseFromRequest, draft);
    }

    private static bool ContextualChoiceMatches(string input, string label)
    {
        var normalizedInput = Regex.Replace(input, @"[^\p{L}\p{Nd}]+", " ").Trim();
        var normalizedLabel = Regex.Replace(label, @"[^\p{L}\p{Nd}]+", " ").Trim();
        return normalizedLabel.Length >= 3 && normalizedInput.Contains(normalizedLabel, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<WrenContextualRecordDraft> BuildContextualRecordDraftAsync(long organizationId, string kind, long? propertyId,
        ETenantDocumentType? checklistType, CancellationToken cancellationToken, string suffix)
    {
        var choices = kind switch
        {
            "lease" => await _dataContext.Leases.AsNoTracking().Where(row => !row.IsDeleted && row.Unit.Property.OrganizationId == organizationId &&
                    !row.Unit.Property.IsDeleted && (!propertyId.HasValue || row.Unit.PropertyId == propertyId.Value)).OrderByDescending(row => row.Id).Take(5)
                .Select(row => new WrenContextualRecordChoice(row.Id, row.Unit.Name, $"/landlord/leases/{row.Id}", "leases-applications", row.Unit.Property.Name)).ToListAsync(cancellationToken),
            "listing" => await _dataContext.Listings.AsNoTracking().Where(row => row.OrganizationId == organizationId && !row.Property.IsDeleted &&
                    (!propertyId.HasValue || row.PropertyId == propertyId.Value)).OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(5)
                .Select(row => new WrenContextualRecordChoice(row.Id, row.ListingNumber ?? $"listing {row.Id}", $"/landlord/listings/{row.Id}", "portfolio", row.Property.Name)).ToListAsync(cancellationToken),
            "expense" => await _dataContext.Expenses.AsNoTracking().Where(row => row.OrganizationId == organizationId && !row.Property.IsDeleted &&
                    (!propertyId.HasValue || row.PropertyId == propertyId.Value)).OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(5)
                .Select(row => new WrenContextualRecordChoice(row.Id, row.Name, $"/landlord/finances?tab=expenses&expenseId={row.Id}", "portfolio", row.Property.Name)).ToListAsync(cancellationToken),
            _ => []
        };
        return new WrenContextualRecordDraft(kind, propertyId, checklistType, choices, suffix);
    }

    private async Task<bool> CanNavigateToContextualChoiceAsync(WrenConversation conversation, WrenContextualRecordDraft draft, long id,
        CancellationToken cancellationToken)
    {
        var org = conversation.OrganizationId;
        var propertyId = draft.PropertyId;
        var action = draft.Kind == "lease" ? WrenActionTypes.ReadLeasesApplications : WrenActionTypes.ReadPortfolio;
        if (!(await AuthorizeWrenActionAsync(action, org, conversation.UserId, cancellationToken)).IsAvailable) return false;
        return draft.Kind switch
        {
            "lease" => await _dataContext.Leases.AsNoTracking().AnyAsync(item => item.Id == id && !item.IsDeleted &&
                item.Unit.Property.OrganizationId == org && !item.Unit.Property.IsDeleted && (!propertyId.HasValue || item.Unit.PropertyId == propertyId), cancellationToken),
            "listing" => await ReadWorkflowListings(org, propertyId).AnyAsync(item => item.Id == id, cancellationToken),
            "expense" => await _dataContext.Expenses.AsNoTracking().AnyAsync(item => item.Id == id && item.OrganizationId == org &&
                !item.Property.IsDeleted && (!propertyId.HasValue || item.PropertyId == propertyId), cancellationToken),
            _ => false
        };
    }

    /// <summary>
    /// Resolves a conversational relative record reference only after the user has asked to view it.
    /// Every query is organization- and (when present) property-scoped, and a non-recent reference
    /// is selected only when the scope contains exactly one matching record.
    /// </summary>
    private async Task<WrenChatResponseDto?> TryResolveContextualRecordViewAsync(
        WrenConversation conversation, long? contextPropertyId, string input, CancellationToken cancellationToken,
        long? contextListingId, long? contextLeaseId)
    {
        var navigationIntent = ViewNavigationIntent.Match(input);
        if (!navigationIntent.Success) navigationIntent = ContextualRecordEditIntent.Match(input);
        if (!navigationIntent.Success) return null;

        var subject = input[navigationIntent.Length..];
        var reference = ContextualRecordReference.Match(subject);
        if (!reference.Success) return null;
        var tail = ContextualRecordTail.Match(subject[reference.Length..]);
        if (!tail.Success) return null;

        var referenceKind = reference.Groups["kind"].Value;
        var kind = NormalizeContextualRecordKind(referenceKind);
        if (kind == null) return null;

        var requiredAction = kind is "lease" or "application"
            ? WrenActionTypes.ReadLeasesApplications
            : WrenActionTypes.ReadPortfolio;
        if (!(await AuthorizeWrenActionAsync(requiredAction, conversation.OrganizationId, conversation.UserId, cancellationToken)).IsAvailable)
            return null;

        // Search every authorized property. ResolvePropertyReadFocusAsync will retain the
        // pinned conversation property only when the user did not name another one.
        var mention = await FindNamedPropertyMentionAsync(conversation.OrganizationId, null, input, cancellationToken);
        if (tail.Groups["scope"].Success && mention == null && !CurrentPropertyAlias.IsMatch(tail.Groups["scope"].Value))
            return new() { Content = "I couldn’t match that property. Say its name or street address and I’ll try again." };
        var focus = await ResolvePropertyReadFocusAsync(conversation, contextPropertyId, AsksAboutPortfolio(input), cancellationToken, mention);
        if (focus.Error != null) return new WrenChatResponseDto { Content = focus.Error };

        var recent = reference.Groups["recent"].Success;
        var suffix = ContextualRecordRouteSuffix(kind, input);
        if (!recent && mention == null && suffix.Length > 0)
        {
            var openId = kind == "listing" ? contextListingId : kind == "lease" ? contextLeaseId : null;
            if (openId is > 0 && await CanNavigateToContextualChoiceAsync(conversation,
                new(kind, focus.Focus?.PropertyId, null), openId.Value, cancellationToken))
                return new() { Content = $"Opening the {kind} editor.", ConversationTitle = "Record details",
                    Navigation = new() { Route = $"/landlord/{kind}s/{openId}{suffix}", Explicit = true } };
        }
        return await ResolveContextualRecordAsync(conversation.OrganizationId, focus.Focus?.PropertyId, kind, recent,
            GetContextualChecklistType(referenceKind), cancellationToken, suffix);
    }

    private static string ContextualRecordRouteSuffix(string kind, string input) => kind switch
    {
        "listing" => GetListingRouteSuffix(input),
        "lease" when Regex.IsMatch(input, @"\bsettings?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) => "/settings",
        "lease" when ContextualRecordEditIntent.IsMatch(input) => "/edit",
        _ => ""
    };

    private Task<WrenChatResponseDto> ResolveContextualRecordAsync(long organizationId, long? propertyId, string kind,
        bool recent, ETenantDocumentType? checklistType, CancellationToken cancellationToken, string listingRouteSuffix = "") => kind switch
    {
        "lease" => ResolveContextualLeaseAsync(organizationId, propertyId, recent, cancellationToken, listingRouteSuffix),
        "listing" => ResolveContextualListingAsync(organizationId, propertyId, recent, listingRouteSuffix, cancellationToken),
        "application" => ResolveContextualApplicationAsync(organizationId, propertyId, recent, cancellationToken),
        "checklist" => ResolveContextualChecklistAsync(organizationId, propertyId, recent, checklistType, cancellationToken),
        "expense" => ResolveContextualExpenseAsync(organizationId, propertyId, recent, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private async Task<WrenChatResponseDto> ResolveContextualLeaseAsync(long organizationId, long? propertyId,
        bool recent, CancellationToken cancellationToken, string routeSuffix = "")
    {
        // Leases predate CreatedAt auditing. IDs are monotonically generated, so newest means highest ID.
        var rows = await _dataContext.Leases.AsNoTracking()
            .Where(row => !row.IsDeleted && row.Unit.Property.OrganizationId == organizationId && !row.Unit.Property.IsDeleted &&
                (!propertyId.HasValue || row.Unit.PropertyId == propertyId.Value))
            .OrderByDescending(row => row.Id).Take(recent ? 1 : 2)
            .Select(row => new { row.Id, Property = row.Unit.Property.Name, Unit = row.Unit.Name })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0) return ContextualRecordMissing("lease", propertyId);
        if (!recent && rows.Count > 1) return ContextualRecordAmbiguous("lease", propertyId);
        var row = rows[0];
        return ContextualRecordResponse("Lease", recent, $"/landlord/leases/{row.Id}{routeSuffix}",
            "leases-applications", SafeMaintenanceLabel(row.Property, true), SafeMaintenanceLabel(row.Unit));
    }

    private async Task<WrenChatResponseDto> ResolveContextualListingAsync(long organizationId, long? propertyId,
        bool recent, string routeSuffix, CancellationToken cancellationToken)
    {
        var rows = await _dataContext.Listings.AsNoTracking()
            .Where(row => row.OrganizationId == organizationId && !row.Property.IsDeleted &&
                (!propertyId.HasValue || row.PropertyId == propertyId.Value))
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(recent ? 1 : 2)
            .Select(row => new { row.Id, Property = row.Property.Name, row.ListingNumber })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0) return ContextualRecordMissing("listing", propertyId);
        if (!recent && rows.Count > 1) return ContextualRecordAmbiguous("listing", propertyId);
        var row = rows[0];
        return ContextualRecordResponse("Listing", recent, $"/landlord/listings/{row.Id}{routeSuffix}",
            "portfolio", SafeMaintenanceLabel(row.Property, true), SafeMaintenanceLabel(row.ListingNumber));
    }

    private async Task<WrenChatResponseDto> ResolveContextualApplicationAsync(long organizationId, long? propertyId,
        bool recent, CancellationToken cancellationToken)
    {
        var rows = await _dataContext.RentalApplications.AsNoTracking()
            .Where(row => row.OrganizationId == organizationId && !row.Property.IsDeleted &&
                (!propertyId.HasValue || row.PropertyId == propertyId.Value))
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(recent ? 1 : 2)
            .Select(row => new { row.Id, Property = row.Property.Name })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0) return ContextualRecordMissing("rental application", propertyId);
        if (!recent && rows.Count > 1) return ContextualRecordAmbiguous("rental application", propertyId);
        var row = rows[0];
        return ContextualRecordResponse("Rental application", recent,
            $"/landlord/listings?tab=applications&applicationId={row.Id}",
            "leases-applications", SafeMaintenanceLabel(row.Property, true));
    }

    private async Task<WrenChatResponseDto> ResolveContextualChecklistAsync(long organizationId, long? propertyId,
        bool recent, ETenantDocumentType? reportType, CancellationToken cancellationToken)
    {
        // Condition reports have their own editable detail route. A transition checklist can point at
        // one of those reports, so omit such duplicates from the handoff candidates.
        var conditionReports = await _dataContext.Checklists.AsNoTracking()
            .Where(row => row.OrganizationId == organizationId && !row.Property.IsDeleted &&
                (!propertyId.HasValue || row.PropertyId == propertyId.Value) && (!reportType.HasValue || row.ChecklistType == reportType))
            .Select(row => new ContextualChecklistRow(
                row.Id,
                row.PropertyId,
                row.UnitId,
                row.CreatedAt,
                row.UnitId.HasValue
                    ? $"/landlord/checklists/property/{row.PropertyId}/unit/{row.UnitId.Value}/checklist/{row.Id}"
                    : $"/landlord/checklists/property/{row.PropertyId}/checklist/{row.Id}",
                row.Title))
            .ToListAsync(cancellationToken);
        var conditionReportIds = conditionReports.Select(row => row.Id).ToHashSet();
        List<ContextualChecklistRow> handoffs = reportType.HasValue ? [] : await _dataContext.LeaseTransitionChecklists.AsNoTracking()
            .Where(row => row.OrganizationId == organizationId && !row.Property.IsDeleted &&
                (!propertyId.HasValue || row.PropertyId == propertyId.Value) &&
                (!row.ConditionReportId.HasValue || !conditionReportIds.Contains(row.ConditionReportId.Value)))
            .Select(row => new ContextualChecklistRow(row.Id, row.PropertyId, row.UnitId, row.CreatedAt,
                $"/landlord/checklists/handoff/{row.Id}", row.Phase.ToString()))
            .ToListAsync(cancellationToken);
        var rows = conditionReports.Concat(handoffs).OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Take(recent ? 1 : 2).ToList();
        if (rows.Count == 0) return ContextualRecordMissing("checklist", propertyId);
        if (!recent && rows.Count > 1) return ContextualRecordAmbiguous("checklist", propertyId);
        var row = rows[0];
        return ContextualRecordResponse(reportType == ETenantDocumentType.ConditionReport ? "Condition report" : "Checklist",
            recent, row.Route, "portfolio", row.Detail);
    }

    private async Task<WrenChatResponseDto> ResolveContextualExpenseAsync(long organizationId, long? propertyId,
        bool recent, CancellationToken cancellationToken)
    {
        var rows = await _dataContext.Expenses.AsNoTracking()
            .Where(row => row.OrganizationId == organizationId && !row.Property.IsDeleted &&
                (!propertyId.HasValue || row.PropertyId == propertyId.Value))
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(recent ? 1 : 2)
            .Select(row => new { row.Id, Property = row.Property.Name, row.Name })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0) return ContextualRecordMissing("expense", propertyId);
        if (!recent && rows.Count > 1) return ContextualRecordAmbiguous("expense", propertyId);
        var row = rows[0];

        return ContextualRecordResponse("Expense", recent,
            $"/landlord/finances?tab=expenses&expenseId={row.Id}",
            "portfolio", SafeMaintenanceLabel(row.Property, true), SafeMaintenanceLabel(row.Name));
    }

    private static WrenChatResponseDto ContextualRecordResponse(string kind, bool recent, string route,
        string sourceKind, params string?[] voiceValues) => new()
    {
        Content = recent ? $"Opening the newest {kind.ToLowerInvariant()}." : $"Opening the {kind.ToLowerInvariant()}.",
        ConversationTitle = $"{kind} details",
        Navigation = new WrenNavigationDto { Route = route, Explicit = true },
        Sources = [BuildSource(sourceKind, DateTime.UtcNow)],
        VoiceDisplayValues = voiceValues
    };

    private static WrenChatResponseDto ContextualRecordMissing(string kind, long? propertyId) => new()
    {
        Content = propertyId.HasValue
            ? $"I couldn’t find a {kind} for this property."
            : $"I couldn’t find a {kind} in this workspace.",
        ConversationTitle = "Record not found"
    };

    private static WrenChatResponseDto ContextualRecordAmbiguous(string kind, long? propertyId) => new()
    {
        Content = propertyId.HasValue
            ? $"There’s more than one {kind} for this property. Would you like the most recent one, or can you tell me which one?"
            : $"There’s more than one {kind} in this workspace. Tell me the property, or ask for the most recent one.",
        ConversationTitle = "Choose a record"
    };

    private static string? NormalizeContextualRecordKind(string kind)
    {
        var normalized = Regex.Replace(kind, @"\s+", " ").Trim().ToLowerInvariant();
        return normalized switch
        {
            "lease" => "lease",
            "listing" or "rental listing" => "listing",
            "application" or "rental application" => "application",
            "checklist" or "condition report" or "move-in checklist" or "move in checklist" or "movein checklist" or
                "move out checklist" or "move-out checklist" or "moveout checklist" => "checklist",
            "expense" => "expense",
            _ => null
        };
    }

    private static ETenantDocumentType? GetContextualChecklistType(string kind) =>
        Regex.Replace(kind, @"[\s-]+", "").ToLowerInvariant() switch
        {
            "conditionreport" => ETenantDocumentType.ConditionReport,
            "moveinchecklist" => ETenantDocumentType.MoveInChecklist,
            "moveoutchecklist" => ETenantDocumentType.MoveOutChecklist,
            _ => null
        };

    // Listing detail pages use dedicated setup routes. Keep the model out of route construction
    // and recognize only an explicit, safe set of landlord requests here.
    private static string GetListingRouteSuffix(string input)
    {
        if (Regex.IsMatch(input, @"\b(?:terms|lease\s+terms|pricing)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "/setup/terms";
        if (Regex.IsMatch(input, @"\b(?:photos?|pictures?|images?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "/setup/photos";
        if (Regex.IsMatch(input, @"\b(?:application|screening)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "/setup/application";
        if (Regex.IsMatch(input, @"\b(?:amenities|features)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "/setup/amenities";
        if (Regex.IsMatch(input, @"\b(?:settings?|configuration)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "/settings";
        if (Regex.IsMatch(input, @"\b(?:edit|change|update)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "/edit";
        if (Regex.IsMatch(input, @"\b(?:setup|set\s*up)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "/setup";
        return string.Empty;
    }
}
