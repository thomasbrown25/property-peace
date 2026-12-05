using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Expense;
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
using brownstone_hub_api.Services.ExpenseService;
using brownstone_hub_api.Services.FeatureReadiness;
using brownstone_hub_api.Services.LeaseService;
using brownstone_hub_api.Services.ListingService;
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.PropertyService;
using brownstone_hub_api.Services.RentCollectionService;
using brownstone_hub_api.Services.SubscriptionService;
using brownstone_hub_api.Services.UnitService;
using brownstone_hub_api.Services.WrenActions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using AICopilotService = brownstone_hub_api.Services.AICopilotService.AICopilotService;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenLandlordWorkflowTests
{
    [Fact]
    public async Task ConfirmAndReplay_RecordExpense_ExecutesExactlyOnce()
    {
        await using var database = await WrenMaintenanceConfirmationTests.CreateDatabaseAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers
            SET Role = 'Manager', CanManageBilling = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            UPDATE Properties SET LandlordId = 201 WHERE Id = 301;
            """);
        var conversation = new WrenConversation
        {
            OrganizationId = 101, UserId = 201, PropertyId = 301,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        db.WrenConversations.Add(conversation);
        await db.SaveChangesAsync();
        var confirmation = new WrenActionConfirmation
        {
            OrganizationId = 101, UserId = 201, ConversationId = conversation.Id,
            ActionType = WrenActionTypes.RecordExpense, FriendlyLabel = "Record expense",
            ActionPayloadJson = """{"propertyId":301,"amount":65,"date":"2026-12-01T00:00:00","name":"Gate repair","category":"Repairs","isPaid":true}""",
            ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        };
        db.WrenActionConfirmations.Add(confirmation);
        await db.SaveChangesAsync();

        var expenses = new Mock<IExpenseService>(MockBehavior.Strict);
        expenses.Setup(service => service.AddExpense(It.Is<AddExpenseDto>(expense =>
                expense.PropertyId == 301 && expense.LandlordId == 201 && expense.Name == "Gate repair" &&
                expense.Category == "Repairs" && expense.Amount == 65m && expense.ExpenseDate.Date == new DateTime(2026, 12, 1) &&
                expense.IsPaid && expense.PaidDate!.Value.Date == new DateTime(2026, 12, 1))))
            .ReturnsAsync(ServiceResponse<LoadExpenseDto>.CreateSuccess(new LoadExpenseDto { Id = 901 }));
        var service = ConfirmationService(db, expenses.Object);

        var first = await service.ConfirmActionAsync(101, 201, confirmation.Id);
        var replay = await service.ConfirmActionAsync(101, 201, confirmation.Id);

        Assert.Equal("completed", first.Data!.Status);
        Assert.Equal("completed", replay.Data!.Status);
        Assert.Equal(1, await db.MaintenanceCommandReceipts.CountAsync());
        expenses.Verify(service => service.AddExpense(It.IsAny<AddExpenseDto>()), Times.Once);
    }

    [Fact]
    public async Task LeaseAcceptsBareAnswersAndSelectsANamedUnitBeforeConfirmation()
    {
        await using var db = await SeedAsync();
        db.Units.AddRange(new Unit { Id = 601, PropertyId = 301, OrganizationId = 101, Name = "Unit A", RentalMode = ERentalMode.LongTerm },
            new Unit { Id = 602, PropertyId = 301, OrganizationId = 101, Name = "Unit B", RentalMode = ERentalMode.LongTerm });
        db.Tenants.Add(new Tenant { Id = 701, OrganizationId = 101, Firstname = "Jamie", Lastname = "Sample" });
        await db.SaveChangesAsync();
        var (wren, _, _, executor) = CreateService(db);

        long? conversationId = null;
        WrenChatResponseDto? final = null;
        var turns = new[] { "Create a lease for Shannon House.", "Unit B", "2027-01-01", "12 months", "1250", "1", "Jamie Sample" };
        for (var index = 0; index < turns.Length; index++)
        {
            var reply = await wren.ChatAsync(101, 201, new WrenChatRequestDto
            {
                ClientRequestId = $"wren-lease-workflow-{index}", ConversationId = conversationId, Message = turns[index]
            });
            Assert.True(reply.Success, $"{turns[index]}: {reply.Message}");
            final = reply.Data!;
            conversationId = final.ConversationId;
            if (index < turns.Length - 1) Assert.Null(final.PendingConfirmation);
        }

        Assert.NotNull(final!.PendingConfirmation);
        var confirmation = await db.WrenActionConfirmations.SingleAsync();
        Assert.Equal(WrenActionTypes.CreateLease, confirmation.ActionType);
        Assert.Contains("\"unitId\":602", confirmation.ActionPayloadJson);
        Assert.Contains("\"tenantId\":701", confirmation.ActionPayloadJson);
        executor.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RenewalCarriesForwardThePaymentScheduleDepositAndAllCurrentTenants()
    {
        await using var db = await SeedAsync();
        db.Units.Add(new Unit { Id = 601, PropertyId = 301, OrganizationId = 101, Name = "Unit A" });
        db.Tenants.AddRange(new Tenant { Id = 701, OrganizationId = 101, Firstname = "Jamie", Lastname = "Sample" },
            new Tenant { Id = 702, OrganizationId = 101, Firstname = "Robin", Lastname = "Example" });
        db.Leases.Add(new Lease
        {
            Id = 801, UnitId = 601, OrganizationId = 101, StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 12, 31), LeaseLength = 12, RentAmount = 3000,
            RentFrequency = "Quarterly", RentDueDay = 10, DepositAmount = 750,
            TenantLeases = [new TenantLease { TenantId = 701 }, new TenantLease { TenantId = 702 }]
        });
        await db.SaveChangesAsync();
        var (wren, _, _, executor) = CreateService(db);

        var reply = await wren.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = "wren-renew-quarterly", ContextLeaseId = 801, ContextPropertyId = 301, Message = "Renew this lease."
        });

        Assert.True(reply.Success, reply.Message);
        Assert.NotNull(reply.Data!.PendingConfirmation);
        Assert.Contains("quarterly", reply.Data.Content);
        Assert.Contains("750", reply.Data.Content);
        var confirmation = await db.WrenActionConfirmations.SingleAsync();
        Assert.Equal(WrenActionTypes.RenewLease, confirmation.ActionType);
        Assert.Contains("\"rentFrequency\":\"Quarterly\"", confirmation.ActionPayloadJson);
        Assert.Contains("\"depositAmount\":750", confirmation.ActionPayloadJson);
        Assert.Contains("\"tenantId\":701", confirmation.ActionPayloadJson);
        Assert.Contains("\"additionalTenantIds\":[702]", confirmation.ActionPayloadJson);
        executor.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NamedPropertyLeaseRenewal_UsesTheLeaseWorkflow_NotListingPublication()
    {
        await using var db = await SeedAsync();
        db.Units.Add(new Unit { Id = 601, PropertyId = 301, OrganizationId = 101, Name = "Unit A" });
        db.Tenants.Add(new Tenant { Id = 701, OrganizationId = 101, Firstname = "Jamie", Lastname = "Sample" });
        db.Leases.Add(new Lease
        {
            Id = 801, UnitId = 601, OrganizationId = 101, StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 12, 31), LeaseLength = 12, RentAmount = 1200,
            RentFrequency = "Monthly", RentDueDay = 1, TenantLeases = [new TenantLease { TenantId = 701 }]
        });
        await db.SaveChangesAsync();
        var (wren, _, _, executor) = CreateService(db);

        var reply = await wren.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = "wren-renew-named-property", Message = "Renew the Shannon House lease."
        });

        Assert.True(reply.Success, reply.Message);
        Assert.DoesNotContain("listing", reply.Data!.Content, StringComparison.OrdinalIgnoreCase);
        var confirmation = await db.WrenActionConfirmations.SingleAsync();
        Assert.Equal(WrenActionTypes.RenewLease, confirmation.ActionType);
        executor.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CapabilitiesAdvertiseOnlyCompletedMutationFlows()
    {
        await using var db = await SeedAsync();
        var (wren, _, _, _) = CreateService(db);

        var reply = await wren.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = "wren-capabilities-supported-mutations", Message = "What can you do?"
        });

        Assert.True(reply.Success, reply.Message);
        Assert.DoesNotContain("record manual rent payments", reply.Data!.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("record expenses", reply.Data.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("create maintenance requests", reply.Data.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("edit request details", reply.Data.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("publish listings", reply.Data.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("create leases", reply.Data.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("renew leases", reply.Data.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("edit property details", reply.Data.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExpenseKeepsThePropertyAmountAndDescriptionWhileAskingForCategory()
    {
        await using var db = await SeedAsync();
        var (wren, expenses, _, executor) = CreateService(db);
        var first = await wren.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = "expense-workflow-1", ContextPropertyId = 301,
            Message = "Record a $65 expense for gate repair yesterday."
        });
        Assert.True(first.Success, first.Message);
        Assert.Contains("category", first.Data!.Content);
        Assert.Null(first.Data.PendingConfirmation);

        var second = await wren.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = "expense-workflow-2", ConversationId = first.Data.ConversationId, Message = "Repairs"
        });
        Assert.True(second.Success, second.Message);
        Assert.NotNull(second.Data!.PendingConfirmation);
        Assert.Contains("gate repair", second.Data.Content);
        Assert.Contains("65", second.Data.Content);
        var draft = await db.WrenActionConfirmations.SingleAsync();
        Assert.Equal(WrenActionTypes.RecordExpense, draft.ActionType);
        Assert.Contains("\"propertyId\":301", draft.ActionPayloadJson);
        expenses.VerifyNoOtherCalls();
        executor.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PublishPreviewsTheOpenListingAndItsExternalDestinationsBeforeWriting()
    {
        await using var db = await SeedAsync();
        db.Listings.Add(new Listing { Id = 401, PropertyId = 301, OrganizationId = 101, CreatedBy = 201, SyndicateToFreeSites = true });
        await db.SaveChangesAsync();
        var (wren, _, listings, executor) = CreateService(db);
        var result = await wren.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = "wren-listing-publish", ContextListingId = 401, Message = "Publish this listing."
        });
        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.Data!.PendingConfirmation);
        Assert.Contains("external publishing destinations", result.Data.Content);
        var draft = await db.WrenActionConfirmations.SingleAsync();
        Assert.Equal(WrenActionTypes.PublishListing, draft.ActionType);
        Assert.Contains("\"id\":401", draft.ActionPayloadJson);
        listings.VerifyNoOtherCalls();
        executor.VerifyNoOtherCalls();
    }

    private static async Task<DataContext> SeedAsync()
    {
        var db = new DataContext(new DbContextOptionsBuilder<DataContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(),
            options => options.EnableNullChecks(false)).Options);
        db.Organizations.Add(new Organization { Id = 101, Name = "Workspace", IsActive = true });
        db.Users.Add(new User { Id = 201, FirstName = "Wren" });
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = 101, UserId = 201,
            Role = "Manager", IsActive = true, CanManageBilling = true, CanManageProperties = true, CanManageLeases = true });
        db.Properties.Add(new Property { Id = 301, LandlordId = 201, OrganizationId = 101, Name = "Shannon House" });
        await db.SaveChangesAsync();
        return db;
    }

    private static (AICopilotService Wren, Mock<IExpenseService> Expenses, Mock<IListingService> Listings,
        Mock<IMaintenanceCommandExecutor> Executor) CreateService(DataContext db)
    {
        var expenses = new Mock<IExpenseService>(MockBehavior.Strict);
        var listings = new Mock<IListingService>(MockBehavior.Strict);
        var executor = new Mock<IMaintenanceCommandExecutor>(MockBehavior.Strict);
        var publication = new ListingPublicationWorkflow(listings.Object, Mock.Of<IFeatureReadinessService>(), Mock.Of<IFeatureGateService>());
        return (new AICopilotService(Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, Mock.Of<IOpenAIService>(MockBehavior.Strict), NullLogger<AICopilotService>.Instance,
            Mock.Of<IRentCollectionService>(), maintenanceCommands: executor.Object, leaseService: Mock.Of<ILeaseService>(MockBehavior.Strict),
            propertyService: Mock.Of<IPropertyService>(MockBehavior.Strict), unitService: Mock.Of<IUnitService>(MockBehavior.Strict), expenseService: expenses.Object,
            listingPublication: publication), expenses, listings, executor);
    }

    private static AICopilotService ConfirmationService(DataContext db, IExpenseService expenses)
    {
        var actors = new Mock<IMaintenanceActorAccessor>();
        actors.Setup(actor => actor.GetCurrentAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MaintenanceActor(201, IsTenant: false, IsLandlord: true));
        return new AICopilotService(Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance,
            Mock.Of<IRentCollectionService>(MockBehavior.Strict), maintenanceCommands:
            new MaintenanceCommandExecutor(db, actors.Object, TimeProvider.System, new MaintenanceTransactionSideEffects()),
            expenseService: expenses);
    }
}
