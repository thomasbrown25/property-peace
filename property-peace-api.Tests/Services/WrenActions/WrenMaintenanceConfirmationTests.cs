using System.Text.Json;
using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Maintenance;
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
using brownstone_hub_api.Services.RentCollectionService;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenMaintenanceConfirmationTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private const long OrganizationId = 101;
    private const long UserId = 201;
    private const long CreatedRequestId = 501;
    private const string ExpectedRoute = "/landlord/maintenance/501";
    private const string Description = "The kitchen sink leaks from the trap.";

    [Fact]
    public async Task ConfirmAndReplay_SameDraftCreatesOneRequestAndReopensWithTheLink()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var draft = await SeedDraftAsync(db);
        var sameDraft = new WrenActionConfirmation
        {
            OrganizationId = OrganizationId, UserId = UserId, ConversationId = draft.ConversationId,
            RequestedByMessageId = draft.RequestedByMessageId, ActionType = draft.ActionType, FriendlyLabel = draft.FriendlyLabel,
            ActionPayloadJson = draft.ActionPayloadJson, ExpiresAt = draft.ExpiresAt
        };
        db.WrenActionConfirmations.Add(sameDraft);
        await db.SaveChangesAsync();
        var maintenance = MaintenanceApi(db);
        var service = Service(db, maintenance.Object);

        var preview = (await service.GetConversationAsync(OrganizationId, UserId, draft.ConversationId)).Data!.Messages.Last();
        Assert.Null(preview.PendingConfirmation!.ResultRoute);
        Assert.Contains(preview.Items, item => item.Title == "Property" && item.Detail == "Shannon House");
        Assert.Contains(preview.Items, item => item.Title == "Unit" && item.Detail == "Unit A");

        var created = await service.ConfirmActionAsync(OrganizationId, UserId, draft.Id);
        var replay = await service.ConfirmActionAsync(OrganizationId, UserId, draft.Id);
        var competingDraft = await service.ConfirmActionAsync(OrganizationId, UserId, sameDraft.Id);
        var reopened = (await service.GetConversationAsync(OrganizationId, UserId, draft.ConversationId)).Data!.Messages.Last();

        Assert.Equal("completed", created.Data!.Status);
        Assert.Equal(ExpectedRoute, created.Data.ResultRoute);
        Assert.Equal(ExpectedRoute, replay.Data!.ResultRoute);
        Assert.Equal(ExpectedRoute, competingDraft.Data!.ResultRoute);
        Assert.Equal(ExpectedRoute, reopened.PendingConfirmation!.ResultRoute);
        Assert.Equal(1, await db.MaintenanceCommandReceipts.CountAsync());
        Assert.Equal(1, await db.MaintenanceRequests.CountAsync());
        maintenance.Verify(x => x.CreateAsync(It.Is<CreateMaintenanceRequestDto>(value => value.PropertyId == 301 &&
            value.UnitId == 401 && value.Description == Description), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(302L, null, null)]
    [InlineData(301L, 402L, null)]
    [InlineData(301L, 401L, 303L)]
    public async Task Confirm_OutOfScopePropertyOrUnit_DoesNotCreate(long propertyId, long? unitId, long? chatPropertyId)
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var draft = await SeedDraftAsync(db, propertyId, unitId, chatPropertyId);
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);

        var result = await Service(db, maintenance.Object).ConfirmActionAsync(OrganizationId, UserId, draft.Id);

        Assert.Equal("denied", result.Data!.Status);
        Assert.Null(result.Data.ResultRoute);
        Assert.Empty(await db.MaintenanceRequests.Select(request => request.Id).ToListAsync());
        Assert.Equal(0, await db.MaintenanceCommandReceipts.CountAsync());
        maintenance.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Confirm_CreationFailureRollsBackTheRequestAndClaim_ThenRetryCreatesOnce()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var draft = await SeedDraftAsync(db);
        var attempts = 0;
        var maintenance = MaintenanceApi(db, () => ++attempts == 1);
        var service = Service(db, maintenance.Object);

        var failed = await service.ConfirmActionAsync(OrganizationId, UserId, draft.Id);
        Assert.Equal(409, failed.StatusCode);
        Assert.Equal("pending", await db.WrenActionConfirmations.Select(confirmation => confirmation.Status).SingleAsync());
        Assert.Equal(0, await db.MaintenanceRequests.CountAsync());
        Assert.Equal(0, await db.MaintenanceCommandReceipts.CountAsync());

        var retried = await service.ConfirmActionAsync(OrganizationId, UserId, draft.Id);
        Assert.Equal(ExpectedRoute, retried.Data!.ResultRoute);
        Assert.Equal(1, await db.MaintenanceRequests.CountAsync());
        Assert.Equal(1, await db.MaintenanceCommandReceipts.CountAsync());
    }

    internal static AICopilotService Service(DataContext db, IMaintenanceRequestApiService maintenance)
    {
        var actors = new Mock<IMaintenanceActorAccessor>();
        actors.Setup(actor => actor.GetCurrentAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MaintenanceActor(UserId, IsTenant: false, IsLandlord: true));
        var commands = new MaintenanceCommandExecutor(db, actors.Object, TimeProvider.System, new MaintenanceTransactionSideEffects());
        return new AICopilotService(Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance,
            Mock.Of<IRentCollectionService>(MockBehavior.Strict), maintenance, commands);
    }

    private static Mock<IMaintenanceRequestApiService> MaintenanceApi(DataContext db, Func<bool>? fail = null)
    {
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);
        maintenance.Setup(api => api.CreateAsync(It.IsAny<CreateMaintenanceRequestDto>(), It.IsAny<CancellationToken>()))
            .Returns(async (CreateMaintenanceRequestDto dto, CancellationToken ct) =>
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO MaintenanceRequests (Id, OrganizationId, PropertyId, UnitId, SubmittedByUserId)
                    VALUES ({CreatedRequestId}, {OrganizationId}, {dto.PropertyId}, {dto.UnitId}, {UserId})
                    """, ct);
                if (fail?.Invoke() == true) throw new DbUpdateConcurrencyException();
                var details = JsonSerializer.Deserialize<MaintenanceRequestDetailDto>(JsonSerializer.Serialize(new
                {
                    Id = CreatedRequestId, dto.PropertyId, dto.UnitId, dto.Description
                }), WebJson)!;
                return MaintenanceApiResult<MaintenanceRequestDetailDto>.Success(details);
            });
        return maintenance;
    }

    private static async Task<WrenActionConfirmation> SeedDraftAsync(DataContext db, long propertyId = 301, long? unitId = 401,
        long? chatPropertyId = null)
    {
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, PropertyId = chatPropertyId };
        db.WrenConversations.Add(conversation);
        var firstMessage = new WrenMessage { Conversation = conversation, Role = "user", Content = "I need a maintenance request." };
        db.WrenMessages.Add(firstMessage);
        await db.SaveChangesAsync();

        var confirmation = new WrenActionConfirmation
        {
            OrganizationId = OrganizationId, UserId = UserId, ConversationId = conversation.Id, RequestedByMessageId = firstMessage.Id,
            ActionType = WrenActionTypes.CreateMaintenanceRequest, FriendlyLabel = "Create maintenance request",
            ActionPayloadJson = JsonSerializer.Serialize(new CreateMaintenanceRequestDto
            {
                PropertyId = propertyId, UnitId = unitId, Description = Description
            }, WebJson),
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        db.WrenActionConfirmations.Add(confirmation);
        await db.SaveChangesAsync();
        db.WrenMessages.Add(new WrenMessage
        {
            ConversationId = conversation.Id, Role = "assistant", Content = "Review this draft.",
            ResponseJson = JsonSerializer.Serialize(new WrenChatResponseDto
            {
                Items = [new() { Title = "Property", Detail = "Shannon House" }, new() { Title = "Unit", Detail = "Unit A" }],
                PendingConfirmation = new() { Id = confirmation.Id, Status = "pending", ResultRoute = "/landlord/maintenance/999" }
            })
        });
        await db.SaveChangesAsync();
        return confirmation;
    }

    internal static async Task<WrenChatRelationalAdversarialTests.RelationalDatabase> CreateDatabaseAsync()
    {
        var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageMaintenance = 1 WHERE OrganizationId = 101 AND UserId = 201;
            ALTER TABLE Properties ADD COLUMN LandlordId INTEGER;
            ALTER TABLE Units ADD COLUMN OrganizationId INTEGER;
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode)
                VALUES (301, 101, 0, 'Shannon House', '', '', '', ''),
                    (302, 102, 0, 'Other workspace', '', '', '', ''),
                    (303, 101, 0, 'Other property', '', '', '', '');
            INSERT INTO Units (Id, PropertyId, Name, OrganizationId) VALUES (401, 301, 'Unit A', 101), (402, 303, 'Unit B', 101);
            CREATE TABLE MaintenanceRequests (
                Id INTEGER PRIMARY KEY, OrganizationId INTEGER NOT NULL, PropertyId INTEGER NOT NULL, UnitId INTEGER,
                SubmittedByUserId INTEGER, SubmittedByTenantId INTEGER, SubmittedUnderLeaseId INTEGER,
                AssignedToType INTEGER NOT NULL DEFAULT 0, AssignedToUserId INTEGER, AssignedContactName TEXT,
                AssignedContactPhone TEXT, AssignedContactEmail TEXT, AssignedAt TEXT, AssignedByUserId INTEGER,
                RowVersion BLOB NOT NULL DEFAULT X'0102', UnitName TEXT NOT NULL DEFAULT '', Title TEXT NOT NULL DEFAULT '',
                Description TEXT NOT NULL DEFAULT '', Status TEXT NOT NULL DEFAULT 'Reported', Priority TEXT NOT NULL DEFAULT 'Medium',
                Urgency TEXT NOT NULL DEFAULT 'Routine', ImageUrl TEXT NOT NULL DEFAULT '', LocationDetails TEXT,
                StructuredIntakeJson TEXT, TriagePolicyVersion TEXT, LandlordSummary TEXT, MissingInformationJson TEXT,
                StopTroubleshooting INTEGER NOT NULL DEFAULT 0, TriagedAtUtc TEXT, AcknowledgeByUtc TEXT, ActionByUtc TEXT,
                EstimateRequired INTEGER NOT NULL DEFAULT 0, ResolutionCycle INTEGER NOT NULL DEFAULT 1, OrderNumber TEXT,
                CreatedAt TEXT NOT NULL DEFAULT '2026-11-30 00:00:00', UpdatedAt TEXT NOT NULL DEFAULT '2026-11-30 00:00:00',
                DeletedAtUtc TEXT, DeletedByUserId INTEGER,
                CompletedAt TEXT, ScheduledDate TEXT, ConversationId INTEGER, ConversationId1 INTEGER, MaintenanceCategoryId INTEGER,
                VendorId INTEGER);
            CREATE TABLE MaintenanceCommandReceipts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT, ActorUserId INTEGER NOT NULL, Operation TEXT NOT NULL,
                IdempotencyKeyHash TEXT NOT NULL, RequestHash TEXT NOT NULL, ResponseJson TEXT, CreatedAtUtc TEXT NOT NULL,
                CompletedAtUtc TEXT, RowVersion BLOB NOT NULL DEFAULT X'');
            CREATE TABLE MaintenanceWorkOrders (
                Id INTEGER PRIMARY KEY, MaintenanceRequestId INTEGER NOT NULL, Status TEXT NOT NULL);
            CREATE TABLE MaintenanceAppointments (
                Id INTEGER PRIMARY KEY, MaintenanceRequestId INTEGER NOT NULL, Status TEXT NOT NULL);
            CREATE TABLE MaintenanceEstimates (
                Id INTEGER PRIMARY KEY, MaintenanceRequestId INTEGER NOT NULL, Status TEXT NOT NULL);
            CREATE UNIQUE INDEX IX_MaintenanceCommandReceipts ON MaintenanceCommandReceipts (ActorUserId, Operation, IdempotencyKeyHash);
            """);
        return database;
    }
}
