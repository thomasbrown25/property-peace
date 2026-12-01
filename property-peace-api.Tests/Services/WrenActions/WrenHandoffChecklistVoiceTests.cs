using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.LeaseTransitionChecklist;
using brownstone_hub_api.Enums;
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
using brownstone_hub_api.Services.LeaseTransitionChecklistService;
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.RentCollectionService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenHandoffChecklistVoiceTests
{
    [Fact]
    public async Task DirectHandoffCommand_UpdatesTheExactNamedItem_AndReturnsTrustedRefreshId()
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageProperties = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            CREATE TABLE LeaseTransitionChecklists (
                Id INTEGER PRIMARY KEY, OrganizationId INTEGER NOT NULL, LandlordId INTEGER NOT NULL,
                PropertyId INTEGER NOT NULL, UnitId INTEGER, LeaseId INTEGER, Phase INTEGER NOT NULL,
                RequestId TEXT NOT NULL, ConditionReportId INTEGER, CreatedAt TEXT NOT NULL, UpdatedAt TEXT);
            CREATE TABLE LeaseTransitionChecklistItems (
                Id INTEGER PRIMARY KEY, LeaseTransitionChecklistId INTEGER NOT NULL, Key TEXT NOT NULL,
                Label TEXT NOT NULL, SortOrder INTEGER NOT NULL, AllowNotApplicable INTEGER NOT NULL,
                Status INTEGER NOT NULL, NotApplicableReason TEXT, CompletedAt TEXT);
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode)
                VALUES (301, 101, 0, 'Shannon House', '1317 Shannonhouse Dr', 'Charlotte', 'NC', '28215');
            INSERT INTO LeaseTransitionChecklists (Id, OrganizationId, LandlordId, PropertyId, Phase, RequestId, CreatedAt)
                VALUES (701, 101, 201, 301, 1, 'handoff-701', '2026-12-01T00:00:00Z');
            INSERT INTO LeaseTransitionChecklistItems
                (Id, LeaseTransitionChecklistId, Key, Label, SortOrder, AllowNotApplicable, Status)
                VALUES (702, 701, 'key-pickup', 'Key pickup', 0, 0, 1),
                       (703, 701, 'utilities', 'Transfer utilities', 1, 1, 1);
            """);

        var handoffs = new Mock<ILeaseTransitionChecklistService>(MockBehavior.Strict);
        handoffs.Setup(service => service.UpdateItem(701, "key-pickup", It.Is<UpdateLeaseTransitionChecklistItemDto>(
                dto => dto.Status == ELeaseTransitionItemStatus.Done && dto.NotApplicableReason == null)))
            .ReturnsAsync(ServiceResponse<LoadLeaseTransitionChecklistDto>.CreateSuccess(new LoadLeaseTransitionChecklistDto { Id = 701 }));
        var service = CreateService(db, handoffs.Object);

        var response = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"handoff-voice-{Guid.NewGuid():N}",
            ContextPropertyId = 301,
            ContextHandoffChecklistId = 701,
            Message = "Mark key pickup complete"
        });

        Assert.True(response.Success, response.Message);
        Assert.Equal(701, response.Data!.ChangedHandoffChecklistId);
        Assert.Contains("Key pickup", response.Data.Content);
        handoffs.VerifyAll();
    }

    private static AICopilotService CreateService(brownstone_hub_api.Data.DataContext db,
        ILeaseTransitionChecklistService handoffs)
    {
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(repository => repository.GetPropertiesByOrganizationId(It.IsAny<long>())).ReturnsAsync([]);
        return new AICopilotService(properties.Object, Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance,
            Mock.Of<IRentCollectionService>(), handoffChecklists: handoffs);
    }
}
