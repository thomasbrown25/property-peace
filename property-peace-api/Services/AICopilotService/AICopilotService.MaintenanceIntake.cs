using System.Text.Json;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Maintenance;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private const string MaintenanceDraftKey = "_maintenanceDraft";
    private static readonly JsonSerializerOptions MaintenanceDraftJson = new(JsonSerializerDefaults.Web);
    private static readonly Regex MaintenanceCreateIntent = new(
        @"\b(?:create|open|file|log|submit|add|start|make|put\s+in|report)\s+(?:(?:me|us|a|an|the|new)\s+)*(?:maintenance\s+(?:request|ticket|issue|problem)|repair\s+(?:request|ticket))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MaintenanceScopeLead = new(@"^(?:at|on|in|for)\s+(?:the\s+)?", RegexOptions.IgnoreCase);
    private static readonly Regex MaintenancePageReference = new(
        @"^(?:at|on|in|for)\s+(?:(?:this|the current|the selected)\s+(?:property|building)|here)\b", RegexOptions.IgnoreCase);
    private static readonly Regex MaintenanceIssueLead = new(
        @"^(?:(?:with|for)\s+)?(?:(?:the\s+)?(?:issue|problem)\s*(?:is\s+|:\s*))?", RegexOptions.IgnoreCase);
    private static readonly Regex MaintenanceUnitLead = new(
        @"^(?:(?:at|for|in)\s+)?(?:unit|apartment|apt\.?|suite)\s+#?\s*", RegexOptions.IgnoreCase);
    private static readonly Regex PropertyWideIssue = new(
        @"\b(?:whole (?:property|building)|entire (?:property|building)|property[- ]wide|building[- ]wide|common area|no(?: specific)? unit)\b",
        RegexOptions.IgnoreCase);
    private static readonly Regex CancelMaintenanceDraft = new(
        @"^\s*(?:never\s+mind|cancel(?: (?:the|this|that) (?:request|draft))?|stop(?: drafting)?|forget it)[.!?\s]*$", RegexOptions.IgnoreCase);

    private sealed record WrenMaintenanceDraft(long? PropertyId, long? UnitId, bool SiteSelected, string? Issue,
        string Awaiting, DateTime ExpiresAtUtc, long StartedByMessageId, MaintenanceMutationDraft? Mutation = null);
    private sealed record WrenMaintenanceTurn(WrenChatResponseDto Response, WrenMaintenanceDraft? Draft = null,
        WrenActionConfirmation? Confirmation = null, string?[]? DisplayValues = null, MaintenanceAccess? Access = null);
    private sealed record MaintenancePropertyChoice(long Id, string? Name, string? Address);
    private sealed record MaintenanceUnitChoice(long Id, string Name);

    private static WrenMaintenanceDraft? ReadMaintenanceDraft(string? json)
    {
        if (string.IsNullOrEmpty(json) || !json.Contains(MaintenanceDraftKey, StringComparison.Ordinal)) return null;
        try
        {
            using var receipt = JsonDocument.Parse(json);
            return receipt.RootElement.TryGetProperty(MaintenanceDraftKey, out var state) &&
                state.Deserialize<WrenMaintenanceDraft>(MaintenanceDraftJson) is { } draft && draft.ExpiresAtUtc > DateTime.UtcNow
                    ? draft : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Match MatchMaintenanceCreateIntent(string message)
    {
        var match = MaintenanceCreateIntent.Match(message);
        if (!match.Success) return match;
        var prefix = message[..match.Index];
        return Regex.IsMatch(prefix, @"\b(?:how (?:do I|should I|can I|to)|don't|do not|not to|what happens if)\b", RegexOptions.IgnoreCase)
            ? Match.Empty : match;
    }

    private async Task<WrenMaintenanceTurn> BuildMaintenanceIntakeAsync(long organizationId, long userId,
        WrenConversation conversation, long userMessageId, long? pagePropertyId, string rawInput, Match createIntent,
        WrenMaintenanceDraft? previousDraft, IReadOnlyList<string?> sensitiveValues, CancellationToken cancellationToken)
    {
        static WrenMaintenanceTurn Reply(string content, WrenMaintenanceDraft? draft = null) => new(
            new WrenChatResponseDto { Content = content, ConversationTitle = "Maintenance request" }, draft);

        if (!(await AuthorizeWrenActionAsync(WrenActionTypes.CreateMaintenanceRequest, organizationId, userId, cancellationToken)).IsAvailable)
            return Reply("You need maintenance management access in this workspace to create a request.");

        if (CancelMaintenanceDraft.IsMatch(rawInput)) return Reply("Okay, I’ve discarded the maintenance draft.");

        var draft = createIntent.Success || previousDraft == null
            ? new WrenMaintenanceDraft(null, null, false, null, "", DateTime.UtcNow.AddMinutes(30), userMessageId)
            : previousDraft;
        var text = (createIntent.Success ? rawInput[(createIntent.Index + createIntent.Length)..] : rawInput)
            .Trim(' ', '\r', '\n', '\t', '.', ',', ':', ';', '!', '?');
        var scopeLead = MaintenanceScopeLead.Match(text);
        var pageReference = MaintenancePageReference.Match(text);
        var wideLocation = PropertyWideIssue.Match(text);
        var properties = await _dataContext.Properties.AsNoTracking()
            .Where(property => property.OrganizationId == organizationId && !property.IsDeleted)
            .Select(property => new MaintenancePropertyChoice(property.Id, property.Name, property.StreetAddress))
            .ToListAsync(cancellationToken);
        var namedProperty = FindMaintenanceProperty(text, properties, scopeLead.Success ? scopeLead.Length : null,
            out var propertyMention, out var ambiguous);
        var explicitProperty = draft.Awaiting == "property" || ambiguous ||
            scopeLead.Success && !pageReference.Success && (namedProperty != null ||
                Regex.IsMatch(text, @"^(?:at|on|in)\b|\bproperty\b|\s+with\s+", RegexOptions.IgnoreCase)) &&
            !MaintenanceUnitLead.IsMatch(text) && !(wideLocation.Success && wideLocation.Index == scopeLead.Length);
        var scopedProperty = namedProperty?.Id ?? (explicitProperty ? null : draft.PropertyId ?? conversation.PropertyId ?? pagePropertyId);
        var property = properties.SingleOrDefault(candidate => candidate.Id == scopedProperty);
        if (namedProperty != null && conversation.PropertyId is long boundId && namedProperty.Id != boundId)
            return Reply("This conversation is for a different property. Open a chat for that property and I can draft the request there.");

        if (property?.Id != draft.PropertyId)
            draft = draft with { PropertyId = property?.Id, UnitId = null, SiteSelected = false };

        var details = text;
        if (propertyMention is { } mention && (mention.Index == 0 || mention.Index == scopeLead.Length))
            details = text[(mention.Index + mention.Length)..];
        else if (pageReference.Success)
            details = text[pageReference.Length..];

        var units = property == null ? [] : await _dataContext.Units.AsNoTracking()
            .Where(unit => unit.PropertyId == property.Id && (unit.OrganizationId == organizationId || unit.OrganizationId == null))
            .Select(unit => new MaintenanceUnitChoice(unit.Id, unit.Name))
            .ToListAsync(cancellationToken);
        var unitLead = MaintenanceUnitLead.Match(TrimMaintenanceDetails(details));
        var namedUnit = units.Select(unit => (Unit: unit, Match: MatchMaintenanceUnit(details, unit, draft.Awaiting == "unit")))
            .Where(candidate => candidate.Match != null).OrderByDescending(candidate => candidate.Match!.Length).ToList();
        var selectedUnit = namedUnit.FirstOrDefault();
        if (selectedUnit.Unit != null && (namedUnit.Count == 1 || selectedUnit.Match!.Length > namedUnit[1].Match!.Length))
        {
            draft = draft with { UnitId = selectedUnit.Unit.Id, SiteSelected = true };
            details = TrimMaintenanceDetails(details)[(selectedUnit.Match!.Index + selectedUnit.Match.Length)..];
        }
        else if (PropertyWideIssue.IsMatch(details))
        {
            draft = draft with { UnitId = null, SiteSelected = true };
            if (draft.Awaiting == "unit") details = "";
        }
        else if (unitLead.Success)
            draft = draft with { UnitId = null, SiteSelected = false };
        else if (property != null && !draft.SiteSelected && !unitLead.Success && units.Count <= 1)
            draft = draft with { UnitId = units.SingleOrDefault()?.Id, SiteSelected = true };

        if (property == null && explicitProperty)
        {
            // Preserve an issue after a clear separator while the landlord clarifies the property.
            var separator = Regex.Match(details, @"\s+with\s+|[.;]\s+", RegexOptions.IgnoreCase);
            details = separator.Success ? details[(separator.Index + separator.Length)..] : "";
        }
        if (unitLead.Success && selectedUnit.Unit == null) details = "";

        var issue = TrimMaintenanceDetails(details);
        issue = issue[MaintenanceIssueLead.Match(issue).Length..];
        issue = WrenDataBoundary.Redact(MaintenancePrivateText.Replace(issue, "[PRIVATE]"), WrenRedactionProfile.UserInput,
            sensitiveValues, maxLength: WrenDataBoundary.MaxItemDetailLength).Text.Trim();
        if (issue.Length >= 3 && (draft.Awaiting != "unit" || draft.SiteSelected))
            draft = draft with { Issue = string.IsNullOrWhiteSpace(draft.Issue) ? issue :
                WrenDataBoundary.Redact($"{draft.Issue} {issue}", WrenRedactionProfile.UserInput,
                    sensitiveValues, maxLength: WrenDataBoundary.MaxItemDetailLength).Text };

        if (property == null)
            return Reply(ambiguous ? "I found more than one property with that name. What’s the full property name or street address?"
                    : "Which property is this maintenance request for? Tell me its name or street address.",
                draft with { Awaiting = "property" });
        if (!draft.SiteSelected || (draft.UnitId.HasValue && units.All(unit => unit.Id != draft.UnitId)))
            return Reply("Which unit is affected, or is this for the whole property?", draft with { Awaiting = "unit", SiteSelected = false });
        if (string.IsNullOrWhiteSpace(draft.Issue))
            return Reply("What’s wrong? Tell me a little about the maintenance issue.", draft with { Awaiting = "issue" });

        const string label = "Create maintenance request";
        var propertyLabel = SafeMaintenanceLabel(property.Name, true) ?? SafeMaintenanceLabel(property.Address, true) ?? "Selected property";
        var unitLabel = draft.UnitId is long unitId
            ? SafeMaintenanceLabel(units.Single(unit => unit.Id == unitId).Name) ?? "Selected unit"
            : "Whole property";
        var site = draft.UnitId.HasValue ? $"{unitLabel} at {propertyLabel}" : propertyLabel;
        var issueLabel = SafeMaintenanceLabel(draft.Issue);
        var confirmation = new WrenActionConfirmation
        {
            OrganizationId = organizationId, UserId = userId, ConversationId = conversation.Id,
            RequestedByMessageId = draft.StartedByMessageId,
            ActionType = WrenActionTypes.CreateMaintenanceRequest, FriendlyLabel = label,
            ActionPayloadJson = JsonSerializer.Serialize(new CreateMaintenanceRequestDto
            {
                PropertyId = property.Id, UnitId = draft.UnitId, Description = draft.Issue
            }, MaintenanceDraftJson),
            ExpiresAt = DateTime.UtcNow.AddMinutes(30)
        };
        return new WrenMaintenanceTurn(new WrenChatResponseDto
        {
            Content = issueLabel == null
                ? $"I’ve drafted a maintenance request for {site}. Review the issue before confirming."
                : $"Create a maintenance request for {site} about {issueLabel}?",
            ConversationTitle = "Maintenance request",
            Items = [new() { Title = "Property", Detail = propertyLabel }, new() { Title = "Unit", Detail = unitLabel },
                new() { Title = "Issue", Detail = draft.Issue }]
        }, Confirmation: confirmation, DisplayValues: [propertyLabel, unitLabel]);
    }

    private static string TrimMaintenanceDetails(string value) => value.Trim(' ', '\r', '\n', '\t', '.', ',', ':', ';', '!', '?', '-');

    private static MaintenancePropertyChoice? FindMaintenanceProperty(string text, List<MaintenancePropertyChoice> properties,
        int? expectedStart, out Match? mention, out bool ambiguous)
    {
        var matches = properties.Select(property => new
        {
            Property = property,
            Match = new[] { property.Name, property.Address, Regex.Replace(property.Name ?? "", @"^the\s+|\s+property$", "", RegexOptions.IgnoreCase) }
                .Select(label => MatchMaintenanceLabel(text, label)).OfType<Match>()
                .Where(match => !expectedStart.HasValue || match.Index == expectedStart)
                .OrderByDescending(match => match.Length).FirstOrDefault()
        }).Where(item => item.Match != null).OrderByDescending(item => item.Match!.Length).ToList();
        var best = matches.FirstOrDefault();
        ambiguous = best != null && matches.Skip(1).Any(other => other.Match!.Index != best.Match!.Index || other.Match.Length == best.Match.Length);
        mention = ambiguous ? null : best?.Match;
        return ambiguous ? null : best?.Property;
    }

    private static Match? MatchMaintenanceUnit(string value, MaintenanceUnitChoice unit, bool awaitingUnit)
    {
        var details = TrimMaintenanceDetails(value);
        var lead = MaintenanceUnitLead.Match(details);
        var label = MatchMaintenanceLabel(details, unit.Name);
        if (label?.Index == 0 && (awaitingUnit || lead.Success)) return label;
        var shortName = MaintenanceUnitLead.Replace(unit.Name, "");
        var shortLabel = MatchMaintenanceLabel(details, shortName, allowShort: true);
        return shortLabel != null && (lead.Success && shortLabel.Index == lead.Length || awaitingUnit && shortLabel.Index == 0)
            ? shortLabel : null;
    }

    private static Match? MatchMaintenanceLabel(string message, string? label, bool allowShort = false)
    {
        if (string.IsNullOrWhiteSpace(label) || (!allowShort && label.Trim().Length < 3)) return null;
        var words = Regex.Matches(label, @"[\p{L}\p{Nd}]+").Select(word => Regex.Escape(word.Value)).ToArray();
        if (words.Length == 0) return null;
        var pattern = @"(?<![\p{L}\p{Nd}])" + string.Join(@"[^\p{L}\p{Nd}]+", words) + @"(?![\p{L}\p{Nd}])";
        var match = Regex.Match(message, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match : null;
    }
}
