using System.Text.Json;
using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Payment;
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
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenRentPaymentMutationTests
{
    private const long OrganizationId = 101;
    private const long UserId = 201;

    [Fact]
    public async Task ConfirmAndReplay_CreatePayment_ExecutesExactlyOnce()
    {
        await using var database = await DatabaseAsync();
        await using var db = database.Context();
        var confirmation = await SeedConfirmationAsync(db, "create", WrenActionTypes.CreateRentPayment);
        var payments = PaymentServiceMock();
        payments.Setup(service => service.AddManualPayment(It.Is<AddPaymentDto>(payment =>
                payment.LeaseId == 401 && payment.Amount == 1200m && payment.PaymentDate.Date == new DateTime(2026, 11, 30)), OrganizationId))
            .ReturnsAsync(ServiceResponse<List<LoadPaymentDto>>.CreateSuccess([
                new() { Id = 901, LeaseId = 401, Amount = 1200m, PaymentDate = new DateTime(2026, 11, 30), CreatedByUserId = UserId }
            ]));
        var service = Service(db, payments.Object);

        var first = await service.ConfirmActionAsync(OrganizationId, UserId, confirmation.Id);
        var replay = await service.ConfirmActionAsync(OrganizationId, UserId, confirmation.Id);

        Assert.Equal("completed", first.Data!.Status);
        Assert.Equal("completed", replay.Data!.Status);
        Assert.Equal(1, await db.MaintenanceCommandReceipts.CountAsync());
        payments.Verify(service => service.AddManualPayment(It.IsAny<AddPaymentDto>(), OrganizationId), Times.Once);
    }

    [Fact]
    public async Task Decline_CreatePayment_DoesNotExecute()
    {
        await using var database = await DatabaseAsync();
        await using var db = database.Context();
        var confirmation = await SeedConfirmationAsync(db, "create", WrenActionTypes.CreateRentPayment);
        var payments = PaymentServiceMock();

        var result = await Service(db, payments.Object).DeclineConfirmationAsync(OrganizationId, UserId, confirmation.Id);

        Assert.Equal("declined", result.Data!.Status);
        Assert.Equal(0, await db.MaintenanceCommandReceipts.CountAsync());
        payments.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Confirm_UpdatePayment_WhenSnapshotChanged_DoesNotExecute()
    {
        await using var database = await DatabaseAsync();
        await using var db = database.Context();
        await SeedPaymentAsync(db, amount: 900m);
        var confirmation = await SeedConfirmationAsync(db, "update", WrenActionTypes.UpdateRentPayment);
        await db.Database.ExecuteSqlRawAsync("UPDATE Payments SET Amount = 901 WHERE Id = 501;");
        var payments = PaymentServiceMock();

        var result = await Service(db, payments.Object).ConfirmActionAsync(OrganizationId, UserId, confirmation.Id);

        Assert.Equal("failed", result.Data!.Status);
        Assert.Contains("changed", result.Data.Message, StringComparison.OrdinalIgnoreCase);
        payments.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Confirm_CreatePayment_WithoutBillingPermission_IsDenied()
    {
        await using var database = await DatabaseAsync(manageBilling: false);
        await using var db = database.Context();
        var confirmation = await SeedConfirmationAsync(db, "create", WrenActionTypes.CreateRentPayment);
        var payments = PaymentServiceMock();

        var result = await Service(db, payments.Object).ConfirmActionAsync(OrganizationId, UserId, confirmation.Id);

        Assert.Equal("denied", result.Data!.Status);
        payments.VerifyNoOtherCalls();
    }

    private static Mock<IPaymentService> PaymentServiceMock() => new(MockBehavior.Strict);

    private static AICopilotService Service(DataContext db, IPaymentService payments)
    {
        var actors = new Mock<IMaintenanceActorAccessor>();
        actors.Setup(actor => actor.GetCurrentAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MaintenanceActor(UserId, IsTenant: false, IsLandlord: true));
        return new AICopilotService(Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance,
            Mock.Of<IRentCollectionService>(MockBehavior.Strict), null,
            new MaintenanceCommandExecutor(db, actors.Object, TimeProvider.System, new MaintenanceTransactionSideEffects()), payments);
    }

    private static async Task<WrenActionConfirmation> SeedConfirmationAsync(DataContext db, string kind, string actionType)
    {
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.WrenConversations.Add(conversation);
        var message = new WrenMessage { Conversation = conversation, Role = "user", Content = "Payment request", CreatedAt = DateTime.UtcNow };
        db.WrenMessages.Add(message);
        await db.SaveChangesAsync();
        object payload = kind == "create"
            ? new { Kind = "create", LeaseId = 401L, PaymentId = (long?)null, Amount = (decimal?)1200m, PaymentDate = (DateTime?)new DateTime(2026, 11, 30), Reference = "Check 12", ExpectedAmount = (decimal?)null, ExpectedPaymentDate = (DateTime?)null, ExpectedReference = (string?)null, ExpectedMethod = (string?)null, ExpectedStatus = (string?)null, ExpectedCreatedByUserId = (long?)null }
            : new { Kind = "update", LeaseId = 401L, PaymentId = (long?)501, Amount = (decimal?)1000m, PaymentDate = (DateTime?)null, Reference = (string?)null, ExpectedAmount = (decimal?)900m, ExpectedPaymentDate = (DateTime?)new DateTime(2026, 11, 1), ExpectedReference = "Check 11", ExpectedMethod = "Manual Entry", ExpectedStatus = "Completed", ExpectedCreatedByUserId = (long?)UserId };
        var confirmation = new WrenActionConfirmation
        {
            OrganizationId = OrganizationId, UserId = UserId, ConversationId = conversation.Id, RequestedByMessageId = message.Id,
            ActionType = actionType, FriendlyLabel = "Rent payment", ActionPayloadJson = JsonSerializer.Serialize(payload),
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        db.WrenActionConfirmations.Add(confirmation);
        await db.SaveChangesAsync();
        return confirmation;
    }

    private static Task SeedPaymentAsync(DataContext db, decimal amount) => db.Database.ExecuteSqlRawAsync($"""
        INSERT INTO Payments (Id, LeaseId, PropertyId, OrganizationId, Amount, PaymentDate, Reference, Method, Status, CreatedByUserId, FeeId, DepositId)
        VALUES (501, 401, 301, {OrganizationId}, {amount}, '2026-11-01', 'Check 11', 'Manual Entry', 'Completed', {UserId}, NULL, NULL);
        """);

    private static async Task<WrenChatRelationalAdversarialTests.RelationalDatabase> DatabaseAsync(bool manageBilling = true)
    {
        var database = await WrenMaintenanceConfirmationTests.CreateDatabaseAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync($"""
            UPDATE OrganizationMembers SET CanManageBilling = {(manageBilling ? 1 : 0)} WHERE OrganizationId = {OrganizationId} AND UserId = {UserId};
            CREATE TABLE Leases (Id INTEGER PRIMARY KEY, UnitId INTEGER NOT NULL, IsDeleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE Payments (Id INTEGER PRIMARY KEY, LeaseId INTEGER NOT NULL, PropertyId INTEGER NOT NULL, OrganizationId INTEGER,
                Amount DECIMAL NOT NULL, PaymentDate TEXT NOT NULL, Reference TEXT, Method TEXT, Status TEXT NOT NULL,
                CreatedByUserId INTEGER, FeeId INTEGER, DepositId INTEGER, StripePaymentIntentId TEXT, StripeChargeId TEXT);
            INSERT INTO Leases (Id, UnitId, IsDeleted) VALUES (401, 401, 0);
            """);
        return database;
    }
}
