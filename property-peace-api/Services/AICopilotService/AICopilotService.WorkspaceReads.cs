using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Property;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AICopilotService;

public partial class AICopilotService
{
    private static readonly Regex WorkspaceViewRequest = new(
        @"^\s*(?:(?:hey[, ]+)?wren[, ]+)?(?:please\s+)?(?:(?:can|could|would|will)\s+you\s+)?(?:please\s+)?(?:(?<explicit>open|go\s+to|take\s+me\s+to|navigate\s+to|pull\s+up|show\s+me\s+the\s+page\s+for)|show(?:\s+me)?|view|display|list|let\s+me\s+see)\s+(?:(?:me|my|the|our|recent)\s+)*(?<topic>calendar(?:\s+tasks)?|tasks?|vendors?|contractors?|expenses?|(?:rental\s+)?applications?|listings?|(?:move[- ](?:in|out)\s+)?checklists?|(?:tenant\s+)?documents?|announcements?|tenants?|property)(?:\s+(?:(?:number|id)\s+)?#?(?<id>[1-9][0-9]*))?(?:\s+page)?\s*[?!.]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private const string VendorReadReceiptKind = "vendor-read-v1";

    private sealed record WorkspaceRow(long Id, string Title, string Detail, string? Value = null);

    private static readonly Regex PropertyViewDescriptor = new(
        @"^(?:the\s+)?(?:(?:property\s+)?page\s+(?:for|of)\s+(?:(?:the\s+)?property\s+(?:(?:called|named)\s+)?)?|property\s+(?:(?:called|named)\s+)?)|\s+property(?:\s+page)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private const string PropertyReferenceToken = "[WREN_PROPERTY_REF]";
    private const string NamedPropertyDestination = "named-property";
    private sealed record NamedPropertyMention(string ModelInput, IReadOnlyList<LoadPropertyDto> Properties);

    private IQueryable<LoadPropertyDto> ReadablePropertyViews(long organizationId, long? propertyId) =>
        _dataContext.Properties.AsNoTracking().Where(row => row.OrganizationId == organizationId && !row.IsDeleted &&
            (!propertyId.HasValue || row.Id == propertyId)).Select(row => new LoadPropertyDto
        {
            Id = row.Id, OrganizationId = row.OrganizationId, Name = row.Name, StreetAddress = row.StreetAddress
        });

    private async Task<WrenChatResponseDto?> TryReadNamedPropertyAsync(long organizationId, long? propertyId,
        long? contextPropertyId, string input, CancellationToken cancellationToken)
    {
        var intent = ViewNavigationIntent.Match(input);
        if (!intent.Success) return null;

        var reference = input[intent.Length..].Trim().TrimEnd('.', '!', '?', ' ');
        if (reference.Length == 0) return null;
        var currentProperty = NormalizeForMatch(reference) is "thisproperty" or "thatproperty" or "currentproperty" or
            "thecurrentproperty" or "selectedproperty" or "theselectedproperty";
        var currentId = propertyId ?? contextPropertyId;
        if (currentProperty && !currentId.HasValue)
            return new() { Content = "Which property would you like to review? Tell me its name or street address." };

        var visible = ReadablePropertyViews(organizationId, propertyId);
        if (currentProperty) visible = visible.Where(row => row.Id == currentId);
        var candidates = await visible.ToListAsync(cancellationToken);
        var matches = currentProperty ? candidates : FindStatusProperties(reference, candidates, organizationId);
        if (!currentProperty && matches.Count == 0)
            matches = FindStatusProperties(PropertyViewDescriptor.Replace(reference, ""), candidates, organizationId);
        if (matches.Count == 0)
            return currentProperty ? new() { Content = "That property isn’t available in this chat’s scope." } : null;
        return BuildNamedPropertyView(matches, intent.Groups["explicit"].Success);
    }

    private async Task<NamedPropertyMention?> FindNamedPropertyMentionAsync(long organizationId, long? propertyId,
        string input, CancellationToken cancellationToken)
    {
        var properties = await ReadablePropertyViews(organizationId, propertyId).ToListAsync(cancellationToken);
        var mentions = new List<(Match Span, LoadPropertyDto Property)>();
        foreach (var property in properties)
        {
            const string propertySuffix = " property";
            var name = property.Name?.Trim() ?? string.Empty;
            var shortName = name.EndsWith(propertySuffix, StringComparison.OrdinalIgnoreCase)
                ? name[..^propertySuffix.Length].TrimEnd() : name;
            foreach (var label in new[] { name, shortName, property.StreetAddress?.Trim() }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (label is not { Length: >= 3 }) continue;
                var words = label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var phrase = string.Join(@"\s+", words.Select(Regex.Escape));
                var pattern = $@"(?<![\p{{L}}\p{{Nd}}]){phrase}(?![\p{{L}}\p{{Nd}}])";
                foreach (Match span in Regex.Matches(input, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    mentions.Add((span, property));
            }
        }
        if (mentions.Count == 0) return null;

        // Replace complete mentions with a type marker before the model sees the question.
        // Keep equal matches for different records so duplicate names require clarification.
        var maskedInput = new StringBuilder(input.Length);
        var matches = new Dictionary<long, LoadPropertyDto>();
        var consumed = 0;
        foreach (var group in mentions.GroupBy(mention => mention.Span.Index).OrderBy(group => group.Key))
        {
            if (group.Key < consumed) continue;
            var length = group.Max(mention => mention.Span.Length);
            maskedInput.Append(input.AsSpan(consumed, group.Key - consumed)).Append(PropertyReferenceToken);
            consumed = group.Key + length;
            foreach (var mention in group.Where(mention => mention.Span.Length == length))
                matches.TryAdd(mention.Property.Id, mention.Property);
        }
        maskedInput.Append(input.AsSpan(consumed));
        return new NamedPropertyMention(maskedInput.ToString(), matches.Values.ToArray());
    }

    private static WrenChatResponseDto BuildNamedPropertyView(IReadOnlyList<LoadPropertyDto> matches, bool explicitNavigation)
    {
        if (matches.Count > 1)
            return new() { Content = "I found more than one property with that name. Which street address should I open?" };

        var property = matches[0];
        var label = SafeMaintenanceLabel(property.Name, true) ?? SafeMaintenanceLabel(property.StreetAddress, true) ?? "this property";
        return new()
        {
            Content = $"Here’s {label}.",
            ConversationTitle = "Property details",
            Sources = [BuildSource("portfolio", DateTime.UtcNow)],
            VoiceDisplayValues = [label],
            Navigation = new()
            {
                Route = FormattableString.Invariant($"/landlord/property/{property.Id}"),
                Explicit = explicitNavigation
            }
        };
    }

    // Use bounded projections of the fields shown in landlord workflows. No file URLs, private
    // notes, financial identifiers, or organization data are passed to a model for these reads.
    private async Task<WrenChatResponseDto?> TryReadWorkspaceAsync(WrenConversation conversation,
        long? contextPropertyId, string input, CancellationToken cancellationToken)
    {
        var match = WorkspaceViewRequest.Match(input);
        if (!match.Success) return null;
        var topic = match.Groups["topic"].Value.ToLowerInvariant();
        var id = long.TryParse(match.Groups["id"].Value, out var recordId) ? recordId : (long?)null;
        var organizationId = conversation.OrganizationId;
        var userId = conversation.UserId;
        var propertyId = conversation.PropertyId;
        if (!propertyId.HasValue && !id.HasValue && topic is not ("property" or "vendor" or "vendors" or "contractor" or "contractors"))
        {
            var contextual = await ResolvePropertyReadFocusAsync(conversation, contextPropertyId, AsksAboutPortfolio(input), cancellationToken);
            if (contextual.Error != null) return new() { Content = contextual.Error };
            propertyId = contextual.Focus?.PropertyId;
        }
        var explicitNavigation = match.Groups["explicit"].Success;
        var limit = WrenDataBoundary.MaxItems + 1;
        var rows = new List<WorkspaceRow>();
        string title;
        string route;
        switch (topic)
        {
            case "calendar":
            case "calendar tasks":
            case "task":
            case "tasks":
                title = "Calendar tasks";
                route = "/landlord/calendar";
                rows = (await _dataContext.LandlordTasks.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && (!propertyId.HasValue || row.PropertyId == propertyId) &&
                        (!id.HasValue || row.Id == id) && (row.Property == null || !row.Property.IsDeleted && row.Property.OrganizationId == organizationId))
                    .OrderByDescending(row => row.DueDate).ThenByDescending(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.Title, row.DueDate, row.Status }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, row.Title, $"{row.DueDate:MMM d, yyyy} · {row.Status}")).ToList();
                break;
            case "vendor":
            case "vendors":
            case "contractor":
            case "contractors":
                if (!(await AuthorizeWrenActionAsync(WrenActionTypes.ReadVendors, organizationId, userId, cancellationToken)).IsAvailable)
                    return new() { Content = "You need owner or manager access to view vendors in this workspace." };
                title = "Vendors";
                route = "/landlord/vendors";
                rows = (await _dataContext.Vendors.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && !row.IsDeleted && (!id.HasValue || row.Id == id))
                    .OrderByDescending(row => row.IsActive).ThenBy(row => row.Name).ThenBy(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.BusinessName, row.Name, row.Category, row.IsActive }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, row.BusinessName ?? row.Name, row.Category ?? "Vendor", row.IsActive ? "Active" : "Inactive")).ToList();
                break;
            case "expense":
            case "expenses":
                title = "Expenses";
                route = PropertyTabRoute("/landlord/finances?tab=expenses", propertyId, "expenses");
                rows = (await _dataContext.Expenses.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && row.Property.OrganizationId == organizationId && !row.Property.IsDeleted &&
                        (!propertyId.HasValue || row.PropertyId == propertyId) && (!id.HasValue || row.Id == id))
                    .OrderByDescending(row => row.ExpenseDate).ThenByDescending(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.Name, row.ExpenseDate, row.Category, row.Amount }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, row.Name, $"{row.ExpenseDate:MMM d, yyyy} · {row.Category}",
                        row.Amount.ToString("C", CultureInfo.GetCultureInfo("en-US")))).ToList();
                break;
            case "application":
            case "applications":
            case "rental application":
            case "rental applications":
                title = "Rental applications";
                route = PropertyTabRoute("/landlord/listings?tab=applications", propertyId, "applications");
                rows = (await _dataContext.RentalApplications.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && row.Property.OrganizationId == organizationId && !row.Property.IsDeleted &&
                        (!propertyId.HasValue || row.PropertyId == propertyId) && (!id.HasValue || row.Id == id))
                    .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.Status, row.CreatedAt }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, $"Application #{row.Id}", $"{row.CreatedAt:MMM d, yyyy} · {row.Status}")).ToList();
                if (id is { } applicationId && rows.Count == 1)
                    route = FormattableString.Invariant($"/landlord/listings?tab=applications&applicationId={applicationId}");
                break;
            case "listing":
            case "listings":
                title = "Listings";
                route = PropertyTabRoute("/landlord/listings", propertyId, "listings");
                rows = (await _dataContext.Listings.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && row.Property.OrganizationId == organizationId && !row.Property.IsDeleted &&
                        (!propertyId.HasValue || row.PropertyId == propertyId) && (!id.HasValue || row.Id == id))
                    .OrderByDescending(row => row.UpdatedAt ?? row.CreatedAt).ThenByDescending(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.ListingNumber, row.Status, row.MonthlyRent, row.DateAvailable }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, row.ListingNumber ?? $"Listing #{row.Id}",
                        row.DateAvailable.HasValue ? $"{row.Status} · Available {row.DateAvailable:MMM d, yyyy}" : row.Status.ToString(),
                        row.MonthlyRent?.ToString("C", CultureInfo.GetCultureInfo("en-US")))).ToList();
                if (id is { } listingId && rows.Count == 1) route = FormattableString.Invariant($"/landlord/listings/{listingId}");
                break;
            case "documents":
            case "document":
            case "tenant document":
            case "tenant documents":
                title = "Documents";
                route = PropertyTabRoute("/landlord/documents", propertyId, "documents");
                rows = (await _dataContext.TenantDocuments.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && !row.IsDeleted && !row.IsPrivate && (!id.HasValue || row.Id == id) &&
                        (!propertyId.HasValue || row.Lease != null && row.Lease.Unit.PropertyId == propertyId ||
                            row.Tenant != null && row.Tenant.Unit != null && row.Tenant.Unit.PropertyId == propertyId))
                    .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.FileName, row.DocumentType, row.ExpirationDate }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, row.FileName, row.DocumentType.ToString(),
                        row.ExpirationDate?.ToString("MMM d, yyyy"))).ToList();
                break;
            case "announcement":
            case "announcements":
                title = "Announcements";
                route = "/landlord/announcements";
                rows = (await _dataContext.Announcements.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && (!id.HasValue || row.Id == id) &&
                        (!propertyId.HasValue || row.Recipients.Any(recipient => recipient.PropertyId == propertyId)))
                    .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.Title, row.ScheduledAt, row.CompletedAt }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, row.Title, row.CompletedAt.HasValue ? $"Sent {row.CompletedAt:MMM d, yyyy}" :
                        row.ScheduledAt.HasValue ? $"Scheduled for {row.ScheduledAt:MMM d, yyyy}" : "Pending")).ToList();
                break;
            case "tenant":
            case "tenants":
                title = "Tenants";
                route = PropertyTabRoute("/landlord/tenants", propertyId, "tenants");
                rows = (await _dataContext.Tenants.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && !row.IsDeleted && (!id.HasValue || row.Id == id) &&
                        (!propertyId.HasValue || row.Unit != null && row.Unit.PropertyId == propertyId ||
                            row.TenantLeases.Any(link => !link.Lease.IsDeleted && link.Lease.Unit.PropertyId == propertyId)))
                    .OrderBy(row => row.Lastname).ThenBy(row => row.Firstname).ThenBy(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.Firstname, row.Lastname }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, $"{row.Firstname} {row.Lastname}".Trim(), $"Tenant #{row.Id}")).ToList();
                if (id is { } tenantId && rows.Count == 1) route = FormattableString.Invariant($"/landlord/tenants/{tenantId}");
                break;
            case "property" when id.HasValue:
                title = "Property";
                route = FormattableString.Invariant($"/landlord/property/{id.Value}");
                rows = (await _dataContext.Properties.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && !row.IsDeleted && row.Id == id &&
                        (!propertyId.HasValue || row.Id == propertyId))
                    .Select(row => new { row.Id, row.Name, row.City, row.State }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, row.Name ?? $"Property #{row.Id}", $"{row.City} {row.State}".Trim())).ToList();
                break;
            case string checklist when checklist.EndsWith("checklist", StringComparison.Ordinal) || checklist.EndsWith("checklists", StringComparison.Ordinal):
                title = "Move-in and move-out checklists";
                route = PropertyTabRoute("/landlord/checklists", propertyId, "checklists");
                var movingIn = topic.StartsWith("move-in", StringComparison.Ordinal) || topic.StartsWith("move in", StringComparison.Ordinal);
                var movingOut = topic.StartsWith("move-out", StringComparison.Ordinal) || topic.StartsWith("move out", StringComparison.Ordinal);
                rows = (await _dataContext.LeaseTransitionChecklists.AsNoTracking()
                    .Where(row => row.OrganizationId == organizationId && row.Property.OrganizationId == organizationId && !row.Property.IsDeleted &&
                        (!propertyId.HasValue || row.PropertyId == propertyId) && (!id.HasValue || row.Id == id) &&
                        (!movingIn || row.Phase == Enums.ELeaseTransitionPhase.MoveIn) && (!movingOut || row.Phase == Enums.ELeaseTransitionPhase.MoveOut))
                    .OrderByDescending(row => row.UpdatedAt ?? row.CreatedAt).ThenByDescending(row => row.Id).Take(limit)
                    .Select(row => new { row.Id, row.Phase, row.Property.Name, row.HandoffPickupAt }).ToListAsync(cancellationToken))
                    .Select(row => new WorkspaceRow(row.Id, $"{row.Phase} checklist #{row.Id}", row.Name ?? "Property",
                        row.HandoffPickupAt?.ToString("MMM d, yyyy"))).ToList();
                if (id is { } transitionId && rows.Count == 1) route = FormattableString.Invariant($"/landlord/checklists/handoff/{transitionId}");
                break;
            default:
                return null;
        }

        var opensPropertySection = !id.HasValue && PageDestinations.Any(page => page.PropertyTab != null && page.RouteFor(propertyId) == route);
        return new WrenChatResponseDto
        {
            ConversationTitle = title,
            Content = rows.Count == 0 ? $"I didn’t find any matching {title.ToLowerInvariant()} in this chat’s scope."
                : rows.Count == limit ? $"Here are up to {WrenDataBoundary.MaxItems} matching records. The page has the full list."
                : $"Here’s what I found under {title.ToLowerInvariant()}.",
            Items = rows.Take(WrenDataBoundary.MaxItems).Select(row => new WrenResultItemDto
                { Title = row.Title, Detail = row.Detail, Value = row.Value }).ToList(),
            VoiceDisplayValues = title is "Tenants" or "Property" or "Vendors"
                ? rows.Take(WrenDataBoundary.MaxItems).Select(row => SafeMaintenanceLabel(row.Title)).ToArray()
                : null,
            Navigation = !id.HasValue || rows.Count == 1 ? new() { Route = route, Explicit = explicitNavigation || opensPropertySection } : null
        };
    }
}
