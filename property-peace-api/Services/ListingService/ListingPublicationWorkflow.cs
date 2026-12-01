using brownstone_hub_api.Config;
using brownstone_hub_api.Dtos.Listing;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.FeatureReadiness;
using brownstone_hub_api.Services.SubscriptionService;

namespace brownstone_hub_api.Services.ListingService;

public sealed class ListingPublicationWorkflow(IListingService listings, IFeatureReadinessService readiness, IFeatureGateService features)
{
    public async Task<ServiceResponse<LoadListingDto>> PublishAsync(long listingId, long? userId, long? organizationId)
    {
        var listing = await listings.GetListingById(listingId);
        if (!listing.Success || listing.Data == null) return listing;

        var (free, premium) = await ResolveExternalDestinationsAsync(userId, organizationId,
            listing.Data.SyndicateToFreeSites, listing.Data.SyndicateToPremiumSites, listingId);
        if (free != listing.Data.SyndicateToFreeSites || premium != listing.Data.SyndicateToPremiumSites)
        {
            var updated = await listings.UpdateListing(new UpdateListingDto
            {
                Id = listingId,
                SyndicateToFreeSites = free,
                SyndicateToPremiumSites = premium
            });
            if (!updated.Success) return updated;
        }

        return await listings.PublishListing(listingId);
    }

    public async Task<(bool? Free, bool? Premium)> ResolveExternalDestinationsAsync(long? userId, long? organizationId,
        bool? free, bool? premium, long? excludeListingId)
    {
        if (!userId.HasValue) return (false, false);
        ListingSyndicationEntitlement entitlement;
        try
        {
            entitlement = await features.GetListingSyndicationEntitlementAsync(userId.Value);
            var decision = await readiness.GetAsync(userId.Value, organizationId, FeatureKeys.ListingSyndication);
            if (!decision.CanInvoke || !entitlement.CanUseCoreDestinations) return (false, false);
        }
        catch
        {
            return (false, false);
        }

        if (free == true && entitlement.MaxActiveExternalListings is { } limit)
        {
            var response = await listings.GetListingsByOrganization();
            if (!response.Success || response.Data == null || response.Data.Count(item => item.Id != excludeListingId &&
                item.Status == EListingStatus.Active && (item.SyndicateToFreeSites || item.SyndicateToPremiumSites)) >= limit)
                return (false, false);
        }

        return (free, entitlement.CanUseExtendedDestinations ? premium : false);
    }
}
