using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Property;
using brownstone_hub_api.Dtos.Unit;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.LeaseService;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.PropertyService;
using brownstone_hub_api.Services.UnitService;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

/// <summary>
/// Server-owned drafts for routine landlord lease and property changes.  Values are deliberately
/// typed before a confirmation is created so model output can never become a write payload.
/// </summary>
public partial class AICopilotService
{
    internal const string LeasePropertyDraftKey = "_leasePropertyDraft";
    internal static readonly JsonSerializerOptions LeasePropertyDraftJson = new(JsonSerializerDefaults.Web);
    private const RegexOptions LeasePropertyOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex LeaseCreateIntent = new(@"\b(?:create|start|add|make)\s+(?:a\s+)?(?:new\s+)?lease\b", LeasePropertyOptions);
    private static readonly Regex LeaseRenewIntent = new(@"\b(?:renew|extend)\s+(?:(?:this|the|my|a)\s+)?(?:(?:[\p{L}\p{Nd}.'’-]+\s+){0,8})lease\b", LeasePropertyOptions);
    private static readonly Regex DollarAmount = new(@"\$\s*(?<amount>[0-9][0-9,]*(?:\.[0-9]{1,2})?)\b", LeasePropertyOptions);
    private static readonly Regex LeaseStart = new(@"\b(?:start(?:ing)?|begin(?:ning)?)\s+(?:on\s+)?(?<date>[A-Za-z]+\s+\d{1,2}(?:,?\s+\d{4})?|\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}/\d{4})\b", LeasePropertyOptions);
    private static readonly Regex LeaseEnd = new(@"\b(?:end(?:ing)?|through|until)\s+(?:on\s+)?(?<date>[A-Za-z]+\s+\d{1,2}(?:,?\s+\d{4})?|\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}/\d{4})\b", LeasePropertyOptions);
    private static readonly Regex LeaseTerm = new(@"\b(?<months>[1-9][0-9]?)\s*months?\b", LeasePropertyOptions);
    private static readonly Regex DueDay = new(@"\b(?:due\s+(?:on\s+)?(?:the\s+)?)?(?<day>[1-2]?[0-9]|3[0-1])(?:st|nd|rd|th)?\s+(?:of\s+)?(?:each\s+)?month\b", LeasePropertyOptions);
    private static readonly Regex TenantReference = new(@"\b(?:for|tenant(?:\s+is)?)\s+(?<name>[A-Za-z][A-Za-z' -]{1,100}?)(?=\s+(?:starting|beginning|ending|through|until|for\s+\$|at\s+\$)|[.!?]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    private static readonly Regex PropertyUpdateIntent = new(@"\b(?:set|change|update)\s+(?:this\s+)?property\s+(?<field>name|address|street(?:\s+address)?|city|state|zip(?:\s+code)?|target\s+rent|target\s+deposit|contact\s+email|contact\s+phone)\s+(?:to|as)\s+(?<value>.+?)\s*[.!?]?\s*$", LeasePropertyOptions);
    private static readonly Regex UnitUpdateIntent = new(@"\b(?:set|change|update)\s+(?:(?:this|the)\s+)?unit\s+(?<field>name|bedrooms?|baths?|bathrooms?|type|square\s+feet|sq\s*ft)\s+(?:to|as)\s+(?<value>.+?)\s*[.!?]?\s*$", LeasePropertyOptions);

    internal sealed record WrenLeasePropertyDraft(string ActionType, long? PropertyId, long? UnitId, long? LeaseId,
        string? TenantName, DateTime? StartDate, DateTime? EndDate, decimal? RentAmount, int? LeaseLength,
        int? RentDueDay, string? Field, string? Value, string Awaiting, DateTime ExpiresAtUtc, long StartedByMessageId);
    private sealed record LeasePropertyMutationPayload(string Kind, long PropertyId, long? UnitId, long? SourceLeaseId,
        long? TenantId, DateTime? StartDate, DateTime? EndDate, decimal? RentAmount, int? LeaseLength, int? RentDueDay,
        string? Field, string? Value, string? ExpectedJson, string? RentFrequency = null, decimal? DepositAmount = null,
        long[]? AdditionalTenantIds = null);
    private sealed record LeaseWorkflowTenant(long Id, string Firstname, string Lastname);
    internal sealed record WrenLeasePropertyTurn(WrenChatResponseDto Response, WrenActionConfirmation? Confirmation = null,
        string?[]? DisplayValues = null, WrenLeasePropertyDraft? Draft = null);
    private sealed record LeasePropertyMutationResult(long PropertyId, long? UnitId, long? LeaseId);

    internal static WrenLeasePropertyDraft? ReadLeasePropertyDraft(string? json)
    {
        if (string.IsNullOrEmpty(json) || !json.Contains(LeasePropertyDraftKey, StringComparison.Ordinal)) return null;
        try
        {
            using var receipt = JsonDocument.Parse(json);
            return receipt.RootElement.TryGetProperty(LeasePropertyDraftKey, out var state) &&
                   state.Deserialize<WrenLeasePropertyDraft>(LeasePropertyDraftJson) is { } draft && draft.ExpiresAtUtc > DateTime.UtcNow
                ? draft : null;
        }
        catch (JsonException) { return null; }
    }

    internal static string? LeasePropertyConfirmationOperation(string actionType) => actionType switch
    {
        WrenActionTypes.CreateLease => "wren.lease.create",
        WrenActionTypes.RenewLease => "wren.lease.renew",
        WrenActionTypes.UpdateProperty => "wren.property.update",
        WrenActionTypes.UpdateUnit => "wren.unit.update",
        _ => null
    };

    private async Task<WrenLeasePropertyTurn?> TryHandleLeasePropertyWorkflowAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, long? contextPropertyId, long? contextLeaseId, string rawInput,
        WrenLeasePropertyDraft? previousDraft, CancellationToken cancellationToken)
    {
        var creating = LeaseCreateIntent.IsMatch(rawInput);
        var renewing = LeaseRenewIntent.IsMatch(rawInput);
        var propertyMatch = PropertyUpdateIntent.Match(rawInput);
        var unitMatch = UnitUpdateIntent.Match(rawInput);
        if ((creating || renewing) && (ViewNavigationIntent.IsMatch(rawInput) || PageOpeningRequest.IsMatch(rawInput))) return null;
        if (!creating && !renewing && !propertyMatch.Success && !unitMatch.Success && previousDraft is null) return null;
        if (previousDraft != null && WorkflowCancel.IsMatch(rawInput))
            return Reply("Okay, I’ve discarded that draft.");
        if (!creating && !renewing && !propertyMatch.Success && !unitMatch.Success &&
            (ViewNavigationIntent.IsMatch(rawInput) || RecordExpenseIntent.IsMatch(rawInput) || PublishListingIntent.IsMatch(rawInput) || PaymentWriteIntent.IsMatch(rawInput)))
            return null;

        var actionType = creating ? WrenActionTypes.CreateLease : renewing ? WrenActionTypes.RenewLease :
            propertyMatch.Success ? WrenActionTypes.UpdateProperty : unitMatch.Success ? WrenActionTypes.UpdateUnit : previousDraft!.ActionType;
        if (previousDraft?.ActionType != actionType) previousDraft = null;
        if (_leaseService is null || _propertyService is null || _unitService is null || _maintenanceCommands is null)
            return actionType == WrenActionTypes.RenewLease ? RenewalUnavailable() : Reply("The requested action tool is not available yet.");
        if (!(await AuthorizeWrenActionAsync(actionType, organizationId, userId, cancellationToken)).IsAvailable)
            return Reply("You need landlord access in this workspace to make that change.");

        if (actionType is WrenActionTypes.UpdateProperty or WrenActionTypes.UpdateUnit)
            return await BuildSettingsDraftAsync(actionType, organizationId, userId, conversation, userMessageId, contextPropertyId,
                propertyMatch, unitMatch, rawInput, previousDraft, cancellationToken);

        return await BuildLeaseDraftAsync(actionType, organizationId, userId, conversation, userMessageId, contextPropertyId,
            contextLeaseId, rawInput, previousDraft, cancellationToken);
    }

    private async Task<WrenLeasePropertyTurn> BuildLeaseDraftAsync(string actionType, long organizationId, long userId,
        WrenConversation conversation, long userMessageId, long? contextPropertyId, long? contextLeaseId, string rawInput,
        WrenLeasePropertyDraft? previous, CancellationToken cancellationToken)
    {
        var renewing = actionType == WrenActionTypes.RenewLease;
        WrenLeasePropertyTurn MissingLeaseDetails(WrenLeasePropertyDraft pending, string question) => renewing
            ? RenewalUnavailable()
            : LeaseFollowUp(actionType, pending, question);

        var (propertyId, mention, error) = await ResolveLeasePropertyTargetAsync(conversation, contextPropertyId, previous, rawInput, cancellationToken);
        var input = mention?.ModelInput ?? rawInput;
        var draft = ParseLeaseValues(input, previous, null) with
        {
            ActionType = actionType, PropertyId = propertyId,
            StartedByMessageId = previous?.StartedByMessageId ?? userMessageId
        };
        if (error != null) return MissingLeaseDetails(draft with { Awaiting = "property" }, error);
        if (propertyId is not > 0) return MissingLeaseDetails(draft with { Awaiting = "property" }, "Which property should this lease be for?");
        var property = await _dataContext.Properties.AsNoTracking().SingleOrDefaultAsync(p => p.Id == propertyId && p.OrganizationId == organizationId && !p.IsDeleted, cancellationToken);
        if (property is null) return Reply("That property is no longer available in this workspace.");

        var units = await _dataContext.Units.AsNoTracking().Where(u => u.PropertyId == property.Id && u.OrganizationId == organizationId)
            .Select(u => new { u.Id, u.Name, u.RentalMode }).ToListAsync(cancellationToken);
        var unitMatches = units.Where(item => MatchesWorkflowUnit(rawInput, item.Name)).Take(2).ToArray();
        var leaseUnitId = contextLeaseId is > 0 ? await _dataContext.Leases.AsNoTracking().Where(lease => lease.Id == contextLeaseId &&
            !lease.IsDeleted && lease.Unit.PropertyId == property.Id && lease.Unit.Property.OrganizationId == organizationId)
            .Select(lease => (long?)lease.UnitId).SingleOrDefaultAsync(cancellationToken) : null;
        var unitId = unitMatches.Length == 1 ? unitMatches[0].Id : previous?.PropertyId == property.Id ? previous.UnitId : null;
        unitId ??= leaseUnitId ?? (units.Count == 1 ? units[0].Id : null);
        if (unitId is null) return MissingLeaseDetails(draft with { UnitId = null, Awaiting = "unit" },
            $"Which unit at {PropertyLabel(property.Name, property.StreetAddress)} should I use? {WorkflowUnitChoices(units.Select(item => item.Name))}");
        var unit = units.SingleOrDefault(u => u.Id == unitId);
        if (unit is null || unit.RentalMode != Enums.ERentalMode.LongTerm) return Reply("That unit is not available for a long-term lease.");

        long? sourceLeaseId = previous?.LeaseId ?? contextLeaseId;
        Lease? source = null;
        if (renewing)
        {
            var candidates = await _dataContext.Leases.AsNoTracking().Where(lease => lease.UnitId == unitId && lease.IsActive &&
                    !lease.IsDeleted && (lease.LeaseAgreement == null || lease.LeaseAgreement.IsDrafted != true) &&
                    lease.Unit.Property.OrganizationId == organizationId &&
                    (lease.OrganizationId == organizationId || lease.OrganizationId == null) &&
                    (sourceLeaseId == null || lease.Id == sourceLeaseId))
                .Take(2).ToListAsync(cancellationToken);
            if (candidates is not [var renewalSource]) return RenewalUnavailable();
            source = renewalSource;
            sourceLeaseId = source.Id;
        }

        var parsed = ParseLeaseValues(input, draft, source) with
        {
            ActionType = actionType,
            PropertyId = property.Id,
            UnitId = unit.Id,
            LeaseId = sourceLeaseId,
            StartedByMessageId = previous?.StartedByMessageId ?? userMessageId
        };
        if (parsed.StartDate is null) return MissingLeaseDetails(parsed with { Awaiting = "start date" }, "What is the lease start date?");
        if (parsed.EndDate is null && parsed.LeaseLength is not (>= 1 and <= 99))
            return MissingLeaseDetails(parsed with { Awaiting = "term" }, "What is the lease end date or term length in months?");
        var endDate = parsed.EndDate ?? parsed.StartDate.Value.AddMonths(parsed.LeaseLength!.Value);
        if (endDate <= parsed.StartDate) return MissingLeaseDetails(parsed with { EndDate = null, Awaiting = "term" }, "The lease end date must be after its start date. What end date should I use?");
        var frequency = source?.RentFrequency?.Trim().ToLowerInvariant() switch
        {
            "weekly" => "Weekly",
            "biweekly" or "bi-weekly" or "fortnightly" => "Biweekly",
            "quarterly" => "Quarterly",
            "yearly" or "annually" => "Yearly",
            null or "" or "monthly" => "Monthly",
            _ => null
        };
        if (frequency == null) return RenewalUnavailable();
        var cadence = frequency.ToLowerInvariant();
        if (parsed.RentAmount is not (> 0 and <= 10_000_000m)) return MissingLeaseDetails(parsed with { Awaiting = "rent" }, $"What is the {cadence} rent?");
        if (parsed.RentDueDay is not (>= 1 and <= 31)) return MissingLeaseDetails(parsed with { Awaiting = "due day" }, "What day should rent be due?");

        var tenantName = parsed.TenantName;
        var tenants = _dataContext.Tenants.AsNoTracking().Where(t => t.OrganizationId == organizationId && !t.IsDeleted);
        List<LeaseWorkflowTenant> tenantMatches;
        if (!string.IsNullOrWhiteSpace(tenantName))
        {
            var normalizedName = tenantName.Trim().ToLowerInvariant();
            tenantMatches = await tenants.Where(t => (t.Firstname + " " + t.Lastname).ToLower() == normalizedName)
                .Select(t => new LeaseWorkflowTenant(t.Id, t.Firstname, t.Lastname)).Take(2).ToListAsync(cancellationToken);
            if (tenantMatches.Count != 1) return MissingLeaseDetails(parsed with { Awaiting = "tenant" },
                tenantMatches.Count == 0 ? $"I couldn’t find tenant {tenantName}. What is the tenant’s full name?" : $"I found more than one tenant named {tenantName}. Please be more specific.");
        }
        else if (source is not null)
        {
            var sourceTenants = _dataContext.Leases.AsNoTracking().Where(l => l.Id == source.Id)
                .SelectMany(l => l.TenantLeases).Select(t => t.TenantId);
            tenantMatches = await tenants.Where(t => sourceTenants.Contains(t.Id)).OrderBy(t => t.Id)
                .Select(t => new LeaseWorkflowTenant(t.Id, t.Firstname, t.Lastname)).ToListAsync(cancellationToken);
        }
        else tenantMatches = [];
        if (tenantMatches.Count == 0) return MissingLeaseDetails(parsed with { Awaiting = "tenant" }, "Who is the tenant for this lease?");

        var payload = new LeasePropertyMutationPayload(actionType == WrenActionTypes.RenewLease ? "renew" : "create", property.Id, unit.Id,
            sourceLeaseId, tenantMatches[0].Id, parsed.StartDate, endDate, parsed.RentAmount, parsed.LeaseLength ?? MonthsBetween(parsed.StartDate.Value, endDate),
            parsed.RentDueDay, null, null, null, frequency, source?.DepositAmount, tenantMatches.Skip(1).Select(t => t.Id).ToArray());
        var label = actionType == WrenActionTypes.RenewLease ? "Renew lease" : "Create lease";
        var occupants = string.Join(", ", tenantMatches.Select(t => $"{t.Firstname} {t.Lastname}"));
        var deposit = payload.DepositAmount is > 0 ? $", with a {payload.DepositAmount:C2} deposit" : "";
        var prompt = $"{label} for {occupants} at {PropertyLabel(property.Name, property.StreetAddress)}, {unit.Name}, from {parsed.StartDate:MMMM d, yyyy} through {endDate:MMMM d, yyyy} at {parsed.RentAmount:C2} {cadence}, due on day {parsed.RentDueDay}{deposit}?";
        var confirmation = NewLeasePropertyConfirmation(organizationId, userId, conversation.Id, userMessageId, actionType, label, payload);
        return new(new WrenChatResponseDto { Content = $"{prompt} Confirm to apply it.", ConversationTitle = label,
            PendingConfirmation = Pending(confirmation, prompt), Items = [new() { Title = label, Detail = prompt, Value = parsed.RentAmount.Value.ToString("C2", CultureInfo.CurrentCulture) }] }, confirmation,
            [PropertyLabel(property.Name, property.StreetAddress), unit.Name, .. tenantMatches.SelectMany(t => new[] { t.Firstname, t.Lastname })]);
    }

    private async Task<WrenLeasePropertyTurn> BuildSettingsDraftAsync(string actionType, long organizationId, long userId,
        WrenConversation conversation, long userMessageId, long? contextPropertyId, Match propertyMatch, Match unitMatch,
        string rawInput, WrenLeasePropertyDraft? previous, CancellationToken cancellationToken)
    {
        var (propertyId, _, error) = await ResolveLeasePropertyTargetAsync(conversation, contextPropertyId, previous, rawInput, cancellationToken);
        var match = propertyMatch.Success ? propertyMatch : unitMatch;
        var field = match.Success ? match.Groups["field"].Value.Trim().ToLowerInvariant() : previous?.Field;
        var value = match.Success ? match.Groups["value"].Value.Trim().Trim('"', '\'') : previous?.Value;
        var draft = new WrenLeasePropertyDraft(actionType, propertyId, null, null, null, null, null, null, null, null,
            field, value, "property", DateTime.UtcNow.AddMinutes(30), previous?.StartedByMessageId ?? userMessageId);
        if (error != null) return new(new() { Content = error }, Draft: draft);
        if (propertyId is not > 0) return new(new() { Content = "Which property should I update?" }, Draft: draft);
        if (string.IsNullOrWhiteSpace(field) || string.IsNullOrWhiteSpace(value)) return Reply("Say the field and its new value so I can prepare the change.");
        var property = await _dataContext.Properties.AsNoTracking().Where(p => p.Id == propertyId && p.OrganizationId == organizationId && !p.IsDeleted)
            .Select(p => new { p.Id, p.Name, p.StreetAddress, p.City, p.State, p.ZipCode, p.Description, p.PropertyType, p.YearBuilt, p.LotSize, p.TargetRent, p.TargetDeposit, p.ContactEmail, p.ContactPhone, p.DateListed, p.IsOccupied, p.LandlordId, p.PrimaryManagerId, p.OperatingAccountId, p.ClientId })
            .SingleOrDefaultAsync(cancellationToken);
        if (property is null) return Reply("That property is no longer available in this workspace.");
        if (actionType == WrenActionTypes.UpdateProperty)
            return BuildPropertyUpdateConfirmation(organizationId, userId, conversation, userMessageId, property, field, value);

        var units = await _dataContext.Units.AsNoTracking().Where(u => u.PropertyId == property.Id && u.OrganizationId == organizationId)
            .Select(u => new { u.Id, u.Name, u.Bedrooms, u.Baths, u.Type, u.SquareFeet, u.IsOccupied, u.RentalMode }).ToListAsync(cancellationToken);
        var selected = units.Count == 1 ? units[0] : units.Where(item => MatchesWorkflowUnit(rawInput, item.Name)).Take(2).ToList() is [var matchUnit] ? matchUnit : null;
        if (selected == null) return new(new() { Content = $"Which unit should I update? {WorkflowUnitChoices(units.Select(item => item.Name))}" },
            Draft: draft with { Awaiting = "unit" });
        return BuildUnitUpdateConfirmation(organizationId, userId, conversation, userMessageId, property, selected, field, value);
    }

    private WrenLeasePropertyTurn BuildPropertyUpdateConfirmation(long organizationId, long userId, WrenConversation conversation, long messageId,
        dynamic property, string field, string value)
    {
        var normalized = field switch { "street" => "street address", "street address" => "street address", "zip" or "zip code" => "zip code", _ => field };
        if (normalized is not ("name" or "address" or "street address" or "city" or "state" or "zip code" or "target rent" or "target deposit" or "contact email" or "contact phone")) return Reply("I can update the property name, address, city, state, zip code, target rent, target deposit, contact email, or contact phone.");
        if ((normalized is "target rent" or "target deposit") && !TryMoney(value, out _)) return Reply("Please give that amount in dollars, for example $1,200.");
        var expected = JsonSerializer.Serialize(new { property.Id, property.Name, property.StreetAddress, property.City, property.State,
            property.ZipCode, property.TargetRent, property.TargetDeposit, property.ContactEmail, property.ContactPhone });
        var payload = new LeasePropertyMutationPayload("property", property.Id, null, null, null, null, null, null, null, null, normalized, value, expected);
        var label = PropertyLabel(property.Name, property.StreetAddress);
        var prompt = $"Update {label}'s {normalized} to {value}?";
        var confirmation = NewLeasePropertyConfirmation(organizationId, userId, conversation.Id, messageId, WrenActionTypes.UpdateProperty, "Update property", payload);
        return new(new WrenChatResponseDto { Content = $"I’m ready to update {label}'s {normalized} to {value}. Confirm to apply the change.", ConversationTitle = "Property settings", PendingConfirmation = Pending(confirmation, prompt), Items = [new() { Title = label, Detail = $"{normalized}: {value}", Value = "Update" }] }, confirmation, [label, value]);
    }

    private WrenLeasePropertyTurn BuildUnitUpdateConfirmation(long organizationId, long userId, WrenConversation conversation, long messageId,
        dynamic property, dynamic unit, string field, string value)
    {
        var normalized = field switch { "bedroom" or "bedrooms" => "bedrooms", "bathroom" or "bathrooms" or "bath" or "baths" => "baths", "sq ft" => "square feet", _ => field };
        if (normalized is not ("name" or "bedrooms" or "baths" or "type" or "square feet")) return Reply("I can update a unit’s name, bedrooms, baths, type, or square feet.");
        if (normalized == "square feet" && (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var feet) || feet < 0)) return Reply("Please give a valid number of square feet.");
        var expected = JsonSerializer.Serialize(new { unit.Id, unit.Name, unit.Bedrooms, unit.Baths, unit.Type, unit.SquareFeet,
            unit.IsOccupied, unit.RentalMode });
        var payload = new LeasePropertyMutationPayload("unit", property.Id, unit.Id, null, null, null, null, null, null, null, normalized, value, expected);
        var label = string.IsNullOrWhiteSpace(unit.Name) ? "Unit" : unit.Name;
        var prompt = $"Update {label} at {PropertyLabel(property.Name, property.StreetAddress)}: set {normalized} to {value}?";
        var confirmation = NewLeasePropertyConfirmation(organizationId, userId, conversation.Id, messageId, WrenActionTypes.UpdateUnit, "Update unit", payload);
        return new(new WrenChatResponseDto { Content = $"I’m ready to update {label}'s {normalized} to {value}. Confirm to apply the change.", ConversationTitle = "Unit settings", PendingConfirmation = Pending(confirmation, prompt), Items = [new() { Title = label, Detail = $"{normalized}: {value}", Value = "Update" }] }, confirmation, [label, value]);
    }

    private async Task<MaintenanceApiResult<LeasePropertyMutationResult>> ExecuteLeasePropertyMutationAsync(WrenActionConfirmation snapshot, CancellationToken cancellationToken)
    {
        var current = await ClaimMaintenanceConfirmationAsync(snapshot, cancellationToken);
        var payload = ReadLeasePropertyMutationPayload(current);
        if (payload is null || _leaseService is null || _propertyService is null || _unitService is null)
            throw new MaintenanceConfirmationRejection("failed", "invalid_payload", "This draft could not be used. Ask Wren to prepare it again.");
        var scopedConversation = await _dataContext.WrenConversations.AsNoTracking().AnyAsync(c => c.Id == current.ConversationId && c.OrganizationId == current.OrganizationId && c.UserId == current.UserId && !c.IsArchived && (c.PropertyId == null || c.PropertyId == payload.PropertyId), cancellationToken);
        if (!scopedConversation) throw LeasePropertyScopeChanged();
        if (payload.Kind is "create" or "renew") return await ExecuteLeaseMutationAsync(current, payload, cancellationToken);
        if (payload.Kind == "property") return await ExecutePropertyMutationAsync(current, payload, cancellationToken);
        return await ExecuteUnitMutationAsync(current, payload, cancellationToken);
    }

    private async Task<MaintenanceApiResult<LeasePropertyMutationResult>> ExecuteLeaseMutationAsync(WrenActionConfirmation current, LeasePropertyMutationPayload payload, CancellationToken cancellationToken)
    {
        var unitExists = await _dataContext.Units.AsNoTracking().AnyAsync(u => u.Id == payload.UnitId && u.PropertyId == payload.PropertyId && u.OrganizationId == current.OrganizationId && u.Property.OrganizationId == current.OrganizationId && u.RentalMode == Enums.ERentalMode.LongTerm, cancellationToken);
        long[] tenantIds = [payload.TenantId!.Value, .. payload.AdditionalTenantIds ?? []];
        var tenantCount = await _dataContext.Tenants.AsNoTracking().CountAsync(t => tenantIds.Contains(t.Id) && t.OrganizationId == current.OrganizationId && !t.IsDeleted, cancellationToken);
        if (!unitExists || tenantCount != tenantIds.Length) throw LeasePropertyScopeChanged();
        if (payload.Kind == "renew" && !await _dataContext.Leases.AsNoTracking().AnyAsync(l => l.Id == payload.SourceLeaseId && l.UnitId == payload.UnitId && !l.IsDeleted && l.Unit.Property.OrganizationId == current.OrganizationId, cancellationToken)) throw LeasePropertyScopeChanged();
        var created = await _leaseService!.AddOrUpdateLease(new UpdateLeaseDto
        {
            PropertyId = payload.PropertyId, UnitId = payload.UnitId!.Value, StartDate = payload.StartDate,
            EndDate = payload.EndDate, RentAmount = payload.RentAmount, LeaseLength = payload.LeaseLength,
            RentFrequency = payload.RentFrequency ?? "Monthly", DepositAmount = payload.DepositAmount,
            RentDueDay = payload.RentDueDay, IsActive = true, IsDrafted = false
        });
        if (!created.Success || created.Data is not { Id: > 0 } lease) throw new MaintenanceConfirmationRejection("failed", "lease_create_failed", "The lease could not be created. Review the details and try again.");
        foreach (var tenantId in tenantIds)
        {
            var tenantAdded = await _leaseService.AddTenantToLease(lease.Id, tenantId);
            if (!tenantAdded.Success) throw new MaintenanceConfirmationRejection("failed", "tenant_assignment_failed", "A tenant could not be assigned, so the lease change could not be saved.");
        }
        FinalizeMaintenanceConfirmation(current, "completed", "completed", payload.Kind == "renew" ? "Lease renewed." : "Lease created.");
        return MaintenanceApiResult<LeasePropertyMutationResult>.Success(new(payload.PropertyId, payload.UnitId, lease.Id));
    }

    private async Task<MaintenanceApiResult<LeasePropertyMutationResult>> ExecutePropertyMutationAsync(WrenActionConfirmation current, LeasePropertyMutationPayload payload, CancellationToken cancellationToken)
    {
        var property = await _dataContext.Properties.AsNoTracking().Where(p => p.Id == payload.PropertyId && p.OrganizationId == current.OrganizationId && !p.IsDeleted).SingleOrDefaultAsync(cancellationToken);
        if (property is null) throw LeasePropertyScopeChanged();
        if (!string.Equals(JsonSerializer.Serialize(new { property.Id, property.Name, property.StreetAddress, property.City, property.State, property.ZipCode, property.TargetRent, property.TargetDeposit, property.ContactEmail, property.ContactPhone }), payload.ExpectedJson, StringComparison.Ordinal)) throw LeasePropertyChanged();
        var dto = ToUpdateProperty(property);
        ApplyPropertyField(dto, payload.Field!, payload.Value!);
        var result = await _propertyService!.AddOrUpdateProperty(dto, [], cancellationToken);
        if (!result.Success) throw new MaintenanceConfirmationRejection("failed", "property_update_failed", "The property could not be updated. Review the details and try again.");
        FinalizeMaintenanceConfirmation(current, "completed", "completed", "Property updated.");
        return MaintenanceApiResult<LeasePropertyMutationResult>.Success(new(property.Id, null, null));
    }

    private async Task<MaintenanceApiResult<LeasePropertyMutationResult>> ExecuteUnitMutationAsync(WrenActionConfirmation current, LeasePropertyMutationPayload payload, CancellationToken cancellationToken)
    {
        var unit = await _dataContext.Units.AsNoTracking()
            .Where(u => u.Id == payload.UnitId && u.PropertyId == payload.PropertyId && u.OrganizationId == current.OrganizationId && u.Property.OrganizationId == current.OrganizationId).SingleOrDefaultAsync(cancellationToken);
        if (unit is null) throw LeasePropertyScopeChanged();
        if (!string.Equals(JsonSerializer.Serialize(new { unit.Id, unit.Name, unit.Bedrooms, unit.Baths, unit.Type, unit.SquareFeet, unit.IsOccupied, unit.RentalMode }), payload.ExpectedJson, StringComparison.Ordinal)) throw LeasePropertyChanged();
        var dto = new UpdateUnitDto
        {
            Id = unit.Id, PropertyId = unit.PropertyId, Name = unit.Name, Bedrooms = unit.Bedrooms,
            Baths = unit.Baths, Type = unit.Type, SquareFeet = unit.SquareFeet, UpdateDetailsOnly = true
        };
        ApplyUnitField(dto, payload.Field!, payload.Value!);
        var result = await _unitService!.AddOrUpdateUnit(dto, cancellationToken);
        if (!result.Success) throw new MaintenanceConfirmationRejection("failed", "unit_update_failed", "The unit could not be updated. Review the details and try again.");
        FinalizeMaintenanceConfirmation(current, "completed", "completed", "Unit updated.");
        return MaintenanceApiResult<LeasePropertyMutationResult>.Success(new(payload.PropertyId, unit.Id, null));
    }

    private static LeasePropertyMutationPayload? ReadLeasePropertyMutationPayload(WrenActionConfirmation confirmation)
    {
        try
        {
            var p = JsonSerializer.Deserialize<LeasePropertyMutationPayload>(confirmation.ActionPayloadJson, MaintenanceConfirmationJson);
            return p switch
            {
                { Kind: "create" or "renew", PropertyId: > 0, UnitId: > 0, TenantId: > 0, StartDate: not null, EndDate: not null, RentAmount: > 0, LeaseLength: > 0, RentDueDay: > 0 and <= 31 } when confirmation.ActionType is WrenActionTypes.CreateLease or WrenActionTypes.RenewLease => p,
                { Kind: "property", PropertyId: > 0, Field: not null, Value: not null, ExpectedJson: not null } when confirmation.ActionType == WrenActionTypes.UpdateProperty => p,
                { Kind: "unit", PropertyId: > 0, UnitId: > 0, Field: not null, Value: not null, ExpectedJson: not null } when confirmation.ActionType == WrenActionTypes.UpdateUnit => p,
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    private static WrenLeasePropertyTurn Reply(string content) => new(new WrenChatResponseDto { Content = content, ConversationTitle = "Landlord workflow" });
    private static WrenPendingConfirmationDto Pending(WrenActionConfirmation confirmation, string prompt) => new() { ActionLabel = confirmation.FriendlyLabel, Status = "pending", Prompt = prompt, ExpiresAt = confirmation.ExpiresAt };
    private static WrenActionConfirmation NewLeasePropertyConfirmation(long org, long user, long conversation, long message, string action, string label, LeasePropertyMutationPayload payload) => new() { OrganizationId = org, UserId = user, ConversationId = conversation, RequestedByMessageId = message, ActionType = action, FriendlyLabel = label, ActionPayloadJson = JsonSerializer.Serialize(payload, MaintenanceConfirmationJson), ExpiresAt = DateTime.UtcNow.AddMinutes(15) };
    private static string PropertyLabel(string? name, string address) => string.IsNullOrWhiteSpace(name) ? address : name.Trim();
    private static int MonthsBetween(DateTime start, DateTime end) => Math.Max(1, (end.Year - start.Year) * 12 + end.Month - start.Month);
    private static bool TryMoney(string text, out decimal value) => decimal.TryParse(text.Trim().TrimStart('$').Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out value) && value >= 0;
    private async Task<(long? PropertyId, NamedPropertyMention? Mention, string? Error)> ResolveLeasePropertyTargetAsync(
        WrenConversation conversation, long? contextPropertyId, WrenLeasePropertyDraft? previous, string input, CancellationToken cancellationToken)
    {
        var mention = await FindNamedPropertyMentionAsync(conversation.OrganizationId, null, input, cancellationToken);
        if (mention is { Properties.Count: > 1 }) return (previous?.PropertyId, mention, "Which property should I use? Say the full name or street address.");
        var named = mention?.Properties[0].Id;
        if (conversation.PropertyId.HasValue && named.HasValue && named != conversation.PropertyId)
            return (previous?.PropertyId, mention, "Open the property you named and choose it for this chat before making the change.");
        var propertyId = named ?? previous?.PropertyId ?? conversation.PropertyId ?? contextPropertyId ??
            (await ReadPropertyFocusAsync(conversation, cancellationToken))?.PropertyId;
        return (propertyId, mention, null);
    }

    private static bool MatchesWorkflowUnit(string input, string? name) => !string.IsNullOrWhiteSpace(name) &&
        Regex.IsMatch(input, $@"(?<![\p{{L}}\p{{Nd}}]){Regex.Escape(name.Trim())}(?![\p{{L}}\p{{Nd}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private static string WorkflowUnitChoices(IEnumerable<string> units)
    {
        var names = units.Select(unit => SafeMaintenanceLabel(unit)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToArray();
        return names.Length > 0 ? $"Options include {string.Join(", ", names)}." : "Say the unit’s name.";
    }
    private static MaintenanceConfirmationRejection LeasePropertyScopeChanged() => new("failed", "invalid_scope", "The record is no longer available in this workspace. Ask Wren to prepare the change again.");
    private static MaintenanceConfirmationRejection LeasePropertyChanged() => new("failed", "version_conflict", "The record changed after this draft was prepared. Review it and ask Wren to prepare the change again.");

    private static WrenLeasePropertyTurn LeaseFollowUp(string actionType, WrenLeasePropertyDraft draft, string message) => new(new WrenChatResponseDto
        {
            Content = message,
            ConversationTitle = actionType == WrenActionTypes.RenewLease ? "Lease renewal" : "New lease"
        }, Draft: draft);

    private static WrenLeasePropertyTurn RenewalUnavailable() => new(new WrenChatResponseDto
    {
        Content = "I can’t prepare a renewal from the verified lease details here. Open the lease in Property Peace to renew it.",
        ConversationTitle = "Lease renewal"
    });

    private static WrenLeasePropertyDraft ParseLeaseValues(string input, WrenLeasePropertyDraft? previous, Lease? source)
    {
        var amountMatch = DollarAmount.Match(input);
        var start = ReadDate(LeaseStart.Match(input)) ?? previous?.StartDate ??
            (source is null ? null : source.EndDate?.Date.AddDays(1));
        var explicitEnd = ReadDate(LeaseEnd.Match(input));
        var end = explicitEnd ?? previous?.EndDate;
        var monthsMatch = LeaseTerm.Match(input);
        var length = monthsMatch.Success && int.TryParse(monthsMatch.Groups["months"].Value, out var months) ? months : previous?.LeaseLength ?? source?.LeaseLength;
        var dueMatch = DueDay.Match(input);
        var due = dueMatch.Success && int.TryParse(dueMatch.Groups["day"].Value, out var day) ? day : previous?.RentDueDay ?? source?.RentDueDay;
        var tenantMatch = TenantReference.Match(input);
        var tenant = tenantMatch.Success ? tenantMatch.Groups["name"].Value.Trim() : previous?.TenantName;
        var amount = amountMatch.Success && TryMoney(amountMatch.Groups["amount"].Value, out var parsed) ? parsed : previous?.RentAmount ?? source?.RentAmount;
        var answer = input.Trim().TrimEnd('.', '!', '?');
        if (previous?.Awaiting == "start date" && DateTime.TryParse(answer, CultureInfo.InvariantCulture, DateTimeStyles.None, out var startAnswer)) start = startAnswer.Date;
        if (previous?.Awaiting == "term")
        {
            if (int.TryParse(answer, out var monthAnswer) && monthAnswer is >= 1 and <= 99) length = monthAnswer;
            else if (DateTime.TryParse(answer, CultureInfo.InvariantCulture, DateTimeStyles.None, out var endAnswer)) end = endAnswer.Date;
        }
        if (previous?.Awaiting == "rent" && TryMoney(answer, out var rentAnswer)) amount = rentAnswer;
        if (previous?.Awaiting == "due day" && int.TryParse(answer, out var dueAnswer)) due = dueAnswer;
        if (previous?.Awaiting == "tenant" && !tenantMatch.Success && !answer.Contains('[', StringComparison.Ordinal)) tenant = answer;
        return new WrenLeasePropertyDraft(previous?.ActionType ?? string.Empty, previous?.PropertyId, previous?.UnitId, previous?.LeaseId,
            tenant, start, end, amount, length, due, null, null, previous?.Awaiting ?? "fields", DateTime.UtcNow.AddMinutes(30), previous?.StartedByMessageId ?? 0);
    }

    private static DateTime? ReadDate(Match match) => match.Success && DateTime.TryParse(match.Groups["date"].Value,
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date) ? date.Date : null;

    private static UpdatePropertyDto ToUpdateProperty(Property property) => new()
    {
        Id = property.Id, Name = property.Name, Description = property.Description, PropertyType = property.PropertyType,
        StreetAddress = property.StreetAddress, City = property.City, State = property.State, ZipCode = property.ZipCode,
        YearBuilt = property.YearBuilt, LotSize = property.LotSize, TargetRent = property.TargetRent, TargetDeposit = property.TargetDeposit,
        LandlordId = property.LandlordId, OrganizationId = property.OrganizationId, PrimaryManagerId = property.PrimaryManagerId,
        OperatingAccountId = property.OperatingAccountId, ClientId = property.ClientId, ContactEmail = property.ContactEmail,
        ContactPhone = property.ContactPhone, MainImageUrl = property.MainImageUrl, DateListed = property.DateListed,
        IsOccupied = property.IsOccupied
    };

    private static void ApplyPropertyField(UpdatePropertyDto dto, string field, string value)
    {
        switch (field)
        {
            case "name": dto.Name = value; break;
            case "address" or "street address": dto.StreetAddress = value; break;
            case "city": dto.City = value; break;
            case "state": dto.State = value; break;
            case "zip code": dto.ZipCode = value; break;
            case "target rent": if (TryMoney(value, out var rent)) dto.TargetRent = rent; break;
            case "target deposit": if (TryMoney(value, out var deposit)) dto.TargetDeposit = deposit; break;
            case "contact email": dto.ContactEmail = value; break;
            case "contact phone": dto.ContactPhone = value; break;
            default: throw new InvalidOperationException("Unsupported property field.");
        }
    }

    private static void ApplyUnitField(UpdateUnitDto dto, string field, string value)
    {
        switch (field)
        {
            case "name": dto.Name = value; break;
            case "bedrooms": dto.Bedrooms = value; break;
            case "baths": dto.Baths = value; break;
            case "type": dto.Type = value; break;
            case "square feet": dto.SquareFeet = int.Parse(value, CultureInfo.InvariantCulture); break;
            default: throw new InvalidOperationException("Unsupported unit field.");
        }
    }
}
