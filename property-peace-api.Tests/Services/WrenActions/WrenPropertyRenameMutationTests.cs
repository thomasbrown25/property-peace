using System.Text.Json;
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
using brownstone_hub_api.Services.RentCollectionService;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenPropertyRenameMutationTests
{
    private const long OrganizationId = 101;
    private const long UserId = 201;
    private const long PropertyId = 301;

    [Fact]
    public async Task Confirm_RenameProperty_ChangesOnlyTheAuthorizedPropertyName()
    {
        await using var database = await WrenMaintenanceConfirmationTests.CreateDatabaseAsync();
        await using var db = database.Context();
        await GrantPropertyPermissionAsync(db);
        var service = Service(db);
        var preview = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "property-rename-preview", ContextPropertyId = PropertyId,
            Message = "Rename this property to Shannon Place", VoiceMode = true
        });
        Assert.True(preview.Success, preview.Message);
        var confirmation = Assert.IsType<WrenPendingConfirmationDto>(preview.Data!.PendingConfirmation);
        Assert.Equal("Shannon House", await db.Properties.Where(item => item.Id == PropertyId).Select(item => item.Name).SingleAsync());

        var result = await service.ConfirmActionAsync(OrganizationId, UserId, confirmation.Id);

        Assert.Equal("completed", result.Data!.Status);
        Assert.Equal("/landlord/property/301?tab=settings", result.Data.ResultRoute);
        var property = await db.Properties.AsNoTracking().Where(item => item.Id == PropertyId)
            .Select(item => new { item.Name, item.StreetAddress }).SingleAsync();
        Assert.Equal("Shannon Place", property.Name);
        Assert.Equal(string.Empty, property.StreetAddress);
        Assert.Equal(1, await db.MaintenanceCommandReceipts.CountAsync());
    }

    [Fact]
    public async Task Confirm_RenameProperty_WhenNameChangedAfterDraft_DoesNotOverwriteIt()
    {
        await using var database = await WrenMaintenanceConfirmationTests.CreateDatabaseAsync();
        await using var db = database.Context();
        await GrantPropertyPermissionAsync(db);
        var confirmation = await SeedConfirmationAsync(db, "Shannon House");
        await db.Database.ExecuteSqlRawAsync("UPDATE Properties SET Name = 'Renamed elsewhere' WHERE Id = 301;");

        var result = await Service(db).ConfirmActionAsync(OrganizationId, UserId, confirmation.Id);

        Assert.Equal("failed", result.Data!.Status);
        Assert.Contains("changed", result.Data.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Renamed elsewhere", await db.Properties.AsNoTracking().Where(item => item.Id == PropertyId).Select(item => item.Name).SingleAsync());
    }

    private static async Task GrantPropertyPermissionAsync(DataContext db) =>
        await db.Database.ExecuteSqlRawAsync("UPDATE OrganizationMembers SET CanManageProperties = 1 WHERE OrganizationId = 101 AND UserId = 201;");

    private static AICopilotService Service(DataContext db)
    {
        var actors = new Mock<IMaintenanceActorAccessor>();
        actors.Setup(actor => actor.GetCurrentAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MaintenanceActor(UserId, IsTenant: false, IsLandlord: true));
        return new AICopilotService(Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance,
            Mock.Of<IRentCollectionService>(MockBehavior.Strict), null,
            new MaintenanceCommandExecutor(db, actors.Object, TimeProvider.System, new MaintenanceTransactionSideEffects()));
    }

    private static async Task<WrenActionConfirmation> SeedConfirmationAsync(DataContext db, string expectedName)
    {
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.WrenConversations.Add(conversation);
        var message = new WrenMessage { Conversation = conversation, Role = "user", Content = "Rename this property to Shannon Place", CreatedAt = DateTime.UtcNow };
        db.WrenMessages.Add(message);
        await db.SaveChangesAsync();
        var confirmation = new WrenActionConfirmation
        {
            OrganizationId = OrganizationId,
            UserId = UserId,
            ConversationId = conversation.Id,
            RequestedByMessageId = message.Id,
            ActionType = WrenActionTypes.RenameProperty,
            FriendlyLabel = "Rename property",
            ActionPayloadJson = JsonSerializer.Serialize(new { PropertyId, ExpectedName = expectedName, NewName = "Shannon Place" }),
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        db.WrenActionConfirmations.Add(confirmation);
        await db.SaveChangesAsync();
        return confirmation;
    }
}
