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
using brownstone_hub_api.Services.AICopilotService;
using brownstone_hub_api.Services.ActionSuppressionService;
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.RentCollectionService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenChecklistConditionVoiceTests
{
    [Fact]
    public async Task DirectConditionCommand_UpdatesOnlyMatchedItem_AndOffersPhoto()
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageProperties = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            CREATE TABLE Checklists (
                Id INTEGER PRIMARY KEY, ChecklistType INTEGER NOT NULL, PropertyId INTEGER NOT NULL,
                OrganizationId INTEGER, LandlordId INTEGER NOT NULL, Title TEXT NOT NULL,
                IsCompleted INTEGER NOT NULL DEFAULT 0, InspectionDate TEXT, UpdatedAt TEXT);
            CREATE TABLE ChecklistItems (
                Id INTEGER PRIMARY KEY, ChecklistId INTEGER NOT NULL, Name TEXT NOT NULL, Category TEXT,
                Condition TEXT, Notes TEXT, HasDamage INTEGER NOT NULL DEFAULT 0, IsChecked INTEGER NOT NULL DEFAULT 0,
                CheckedAt TEXT, SortOrder INTEGER NOT NULL DEFAULT 0);
            INSERT INTO Checklists (Id, ChecklistType, PropertyId, OrganizationId, LandlordId, Title)
                VALUES (901, 44, 301, 101, 201, 'Condition report');
            INSERT INTO ChecklistItems (Id, ChecklistId, Name, Category, Condition, IsChecked, SortOrder)
                VALUES (902, 901, 'Wall', 'Master Bedroom', NULL, 0, 0),
                       (903, 901, 'Sink', 'Kitchen', NULL, 0, 1);
            """);
        var service = CreateService(db);

        var response = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"checklist-condition-{Guid.NewGuid():N}",
            ContextPropertyId = 301,
            Message = "Mark the master bedroom wall as needing cleaning."
        });

        Assert.True(response.Success, response.Message);
        Assert.Contains("needs cleaning", response.Data!.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("NC", await db.Set<brownstone_hub_api.Models.ChecklistItem>()
            .Where(item => item.Id == 902).Select(item => item.Condition).SingleAsync());
        Assert.Null(await db.Set<brownstone_hub_api.Models.ChecklistItem>()
            .Where(item => item.Id == 903).Select(item => item.Condition).SingleAsync());
        Assert.NotNull(response.Data.ChecklistPhoto);
        Assert.Equal(901, response.Data.ChecklistPhoto!.ChecklistId);
        Assert.Equal(902, response.Data.ChecklistPhoto.ItemId);

        var skipped = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"checklist-photo-skip-{Guid.NewGuid():N}",
            ConversationId = response.Data.ConversationId,
            ContextPropertyId = 301,
            Message = "No"
        });

        Assert.True(skipped.Success, skipped.Message);
        Assert.Contains("Kitchen Sink", skipped.Data!.Content);

        var correction = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"checklist-condition-correction-{Guid.NewGuid():N}",
            ConversationId = response.Data.ConversationId,
            ContextPropertyId = 301,
            Message = "Mark the master bedroom wall as needing improvement."
        });

        Assert.True(correction.Success, correction.Message);
        Assert.Equal(902, correction.Data!.ChecklistPhoto!.ItemId);
        Assert.Equal("NI", await db.ChecklistItems.Where(item => item.Id == 902).Select(item => item.Condition).SingleAsync());
        Assert.Null(await db.ChecklistItems.Where(item => item.Id == 903).Select(item => item.Condition).SingleAsync());
    }

    private static AICopilotService CreateService(brownstone_hub_api.Data.DataContext db)
    {
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(repository => repository.GetPropertiesByOrganizationId(It.IsAny<long>()))
            .ReturnsAsync([]);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(service => service.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new() { Scopes = [] }));
        model.Setup(service => service.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new() { Content = "model answer" }));
        return new AICopilotService(properties.Object, Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, model.Object, NullLogger<AICopilotService>.Instance,
            Mock.Of<IRentCollectionService>(MockBehavior.Strict));
    }
}
