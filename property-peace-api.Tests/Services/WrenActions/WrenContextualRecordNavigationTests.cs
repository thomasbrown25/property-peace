using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.Applications;
using brownstone_hub_api.Repositories.Checklists;
using brownstone_hub_api.Repositories.Conversations;
using brownstone_hub_api.Repositories.Leases;
using brownstone_hub_api.Repositories.MaintenanceRequests;
using brownstone_hub_api.Repositories.Payments;
using brownstone_hub_api.Repositories.Properties;
using brownstone_hub_api.Repositories.Tenants;
using brownstone_hub_api.Repositories.Users;
using brownstone_hub_api.Services.ActionSuppressionService;
using brownstone_hub_api.Services.AICopilotService;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.PaymentService;
using brownstone_hub_api.Services.RentCollectionService;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenContextualRecordNavigationTests
{
    private const long OrganizationId = 981;
    private const long UserId = 982;

    [Fact]
    public async Task Chat_NamedPropertyOverridesPinnedChat_WhenOpeningLatestLease()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 101, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" },
            new Property { Id = 102, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Victoria Avenue" });
        db.Units.AddRange(new Unit { Id = 201, PropertyId = 101, Name = "Main" }, new Unit { Id = 202, PropertyId = 102, Name = "Suite" });
        db.Leases.AddRange(new Lease { Id = 501, OrganizationId = OrganizationId, UnitId = 201 }, new Lease { Id = 777, OrganizationId = OrganizationId, UnitId = 202 });
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, PropertyId = 101, Title = "Shannon House" };
        db.WrenConversations.Add(conversation);
        await db.SaveChangesAsync();

        var service = Service(db);
        var result = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "named-property-latest-lease", ConversationId = conversation.Id,
            Message = "Open the latest lease for Victoria Avenue."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation!.Route.Should().Be("/landlord/leases/777");
    }

    [Fact]
    public async Task Chat_ContextualListingTerms_UsesTheVerifiedSetupTermsRoute()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" });
        db.Listings.AddRange(new Listing { Id = 301, OrganizationId = OrganizationId, PropertyId = 101, CreatedBy = UserId, CreatedAt = DateTime.UtcNow },
            new Listing { Id = 302, OrganizationId = OrganizationId, PropertyId = 101, CreatedBy = UserId, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var result = await Service(db).ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "listing-terms-route", ContextListingId = 301, Message = "Edit this listing’s terms."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation!.Route.Should().Be("/landlord/listings/301/setup/terms");
    }

    [Fact]
    public async Task Chat_LatestOneCompletesARememberedLeaseChoice()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" });
        db.Units.AddRange(new Unit { Id = 201, PropertyId = 101, Name = "Unit A" }, new Unit { Id = 202, PropertyId = 101, Name = "Unit B" });
        db.Leases.AddRange(new Lease { Id = 501, OrganizationId = OrganizationId, UnitId = 201 }, new Lease { Id = 502, OrganizationId = OrganizationId, UnitId = 202 });
        await db.SaveChangesAsync();
        var service = Service(db);
        var request = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "ambiguous-lease-choice", PropertyId = 101, Message = "Open the lease."
        });
        request.Data!.Navigation.Should().BeNull();
        request.Data.Content.Should().Contain("more than one");

        var selected = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "select-latest-lease", ConversationId = request.Data.ConversationId, Message = "The latest one."
        });
        selected.Success.Should().BeTrue(selected.Message);
        selected.Data!.Navigation!.Route.Should().Be("/landlord/leases/502");
    }

    private static DataContext Db() => new(new DbContextOptionsBuilder<DataContext>()
        .UseInMemoryDatabase($"wren-contextual-records-{Guid.NewGuid()}", options => options.EnableNullChecks(false)).Options);

    private static void SeedAuthority(DataContext db)
    {
        db.Organizations.Add(new Organization { Id = OrganizationId, Name = "Current Org", IsActive = true });
        db.Users.Add(new User { Id = UserId, FirstName = "Wren", Email = "wren-contextual@example.test" });
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = OrganizationId, UserId = UserId, Role = "Viewer", IsActive = true });
    }

    private static AICopilotService Service(DataContext db) => new(
        Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(), Mock.Of<IPaymentRepository>(),
        Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(), Mock.Of<IChecklistRepository>(),
        Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(), Mock.Of<IUserRepository>(), db,
        Mock.Of<IOpenAIService>(MockBehavior.Strict), NullLogger<AICopilotService>.Instance,
        Mock.Of<IRentCollectionService>(MockBehavior.Strict), null, null, Mock.Of<IPaymentService>());
}
