using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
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
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.PaymentService;
using brownstone_hub_api.Services.RentCollectionService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenPaymentDraftTests
{
    [Fact]
    public async Task RentFollowUpDraftCanBeRevisedWithoutAConfirmationOrDeliveryCall()
    {
        await using var fixture = new WrenTenantMessagePreviewTests.Fixture();
        var result = await fixture.Chat("Follow up with the Edgemont tenant about rent. Be nice about it, they’re usually on time.");
        var draft = Assert.IsType<WrenTenantMessageDraftDto>(result.TenantMessageDraft);
        Assert.Contains("usually on time", draft.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.PendingConfirmation);
        Assert.Contains(result.Sources, source => source.Kind == "rent-collection");

        const string edited = "Hi Casey,\n\nCould we check in about rent when you have a chance?\n\nThank you.";
        var revision = await fixture.Chat($"Replace the draft with:\n{edited}", result.ConversationId);
        Assert.Equal(edited, revision.TenantMessageDraft?.Message);
        Assert.Null(revision.PendingConfirmation);
        Assert.Contains("Nothing was sent", revision.Content, StringComparison.OrdinalIgnoreCase);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RentFollowUpWithAnUnclearBalanceDoesNotDraftOrSend()
    {
        await using var fixture = new WrenTenantMessagePreviewTests.Fixture { OverdueAmount = 0m };
        var result = await fixture.Chat("Follow up with the Edgemont tenant about rent.");

        Assert.Contains("couldn’t verify an overdue rent balance", result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.TenantMessageDraft);
        Assert.Null(result.PendingConfirmation);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Yesterday", -1)]
    [InlineData("Today", 0)]
    [InlineData("2 days ago", -2)]
    public async Task RecordPayment_MissingDate_PreservesDraftAndResolvesRelativeDateBeforeConfirmation(string answer, int days)
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageProperties = 1, CanManageBilling = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            CREATE TABLE Leases (Id INTEGER PRIMARY KEY, UnitId INTEGER NOT NULL, Name TEXT, IsDeleted INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1);
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode)
                VALUES (301, 101, 0, 'Shannon House', '1317 Shannonhouse Dr', 'Charlotte', 'NC', '28215');
            INSERT INTO Units (Id, PropertyId, Name) VALUES (401, 301, 'Unit A');
            INSERT INTO Leases (Id, UnitId, IsDeleted) VALUES (501, 401, 0);
            """);
        var payments = new Mock<IPaymentService>(MockBehavior.Strict);
        var service = Service(db, payments.Object);

        var draft = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-missing-date-{Guid.NewGuid():N}", ContextPropertyId = 301,
            ContextLeaseId = 501, Message = "Record a $1,200 rent payment."
        });

        Assert.True(draft.Success, draft.Message);
        Assert.Contains("what date", draft.Data!.Content, StringComparison.OrdinalIgnoreCase);
        var preview = Assert.IsType<WrenRecordPaymentPreviewDto>(draft.Data.RecordPaymentPreview);
        Assert.Equal(501, preview.LeaseId);
        Assert.Equal(301, preview.PropertyId);
        Assert.Equal(1200m, preview.Amount);
        Assert.Null(preview.PaymentDate);
        Assert.False(preview.IsReadyForConfirmation);
        Assert.Null(draft.Data.PendingConfirmation);

        var dated = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-relative-date-{Guid.NewGuid():N}", ConversationId = draft.Data.ConversationId,
            ContextPropertyId = 301, ContextLeaseId = 501, Message = answer
        });

        Assert.True(dated.Success, dated.Message);
        Assert.NotNull(dated.Data!.PendingConfirmation);
        var confirmedPreview = Assert.IsType<WrenRecordPaymentPreviewDto>(dated.Data.RecordPaymentPreview);
        Assert.Equal(DateTime.Today.AddDays(days).ToString("yyyy-MM-dd"), confirmedPreview.PaymentDate);
        Assert.True(confirmedPreview.IsReadyForConfirmation);
        payments.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnrelatedMaintenanceRequest_DoesNotResumeAnIncompletePaymentDraft(bool dismiss)
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageProperties = 1, CanManageBilling = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            CREATE TABLE Leases (Id INTEGER PRIMARY KEY, UnitId INTEGER NOT NULL, Name TEXT, IsDeleted INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1);
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode)
                VALUES (301, 101, 0, 'Shannon House', '1317 Shannonhouse Dr', 'Charlotte', 'NC', '28215'),
                       (302, 101, 0, 'Willow House', '22 Fixture Ave', 'Charlotte', 'NC', '28215');
            INSERT INTO Units (Id, PropertyId, Name) VALUES (401, 301, 'Unit A');
            INSERT INTO Leases (Id, UnitId, IsDeleted) VALUES (501, 401, 0);
            """);
        var payments = new Mock<IPaymentService>(MockBehavior.Strict);
        var service = Service(db, payments.Object);

        var draft = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-cancel-route-{Guid.NewGuid():N}", ContextPropertyId = 301,
            ContextLeaseId = 501, Message = "Record a $100 rent payment."
        });
        Assert.True(draft.Success, draft.Message);
        Assert.Contains("what date", draft.Data!.Content, StringComparison.OrdinalIgnoreCase);

        if (dismiss)
        {
            var cancelled = await service.ChatAsync(101, 201, new WrenChatRequestDto
            {
                ClientRequestId = "dismiss-partial-payment-review", ConversationId = draft.Data.ConversationId,
                ContextPropertyId = 302, Message = "cancel this payment"
            });
            Assert.True(cancelled.Success, cancelled.Message);
            Assert.Contains("discarded the rent payment draft", cancelled.Data!.Content);
            Assert.Null(cancelled.Data.RecordPaymentPreview);
        }

        var unrelated = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-cancel-route-next-{Guid.NewGuid():N}", ConversationId = draft.Data.ConversationId,
            ContextPropertyId = 301, ContextLeaseId = 501, Message = "Create a maintenance request for a leaking faucet."
        });

        Assert.True(unrelated.Success, unrelated.Message);
        Assert.DoesNotContain("what date should I record", unrelated.Data!.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Null(unrelated.Data.RecordPaymentPreview);
        payments.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedPaymentDraftKeepsItsPropertyAcrossTurnsOnAnotherLeasePage(bool switchChat)
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageProperties = 1, CanManageBilling = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            CREATE TABLE Leases (Id INTEGER PRIMARY KEY, UnitId INTEGER NOT NULL, Name TEXT, IsDeleted INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1);
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode)
                VALUES (301, 101, 0, 'Shannon House', '1317 Shannonhouse Dr', 'Charlotte', 'NC', '28215'),
                       (302, 101, 0, 'Willow House', '22 Fixture Ave', 'Charlotte', 'NC', '28215');
            INSERT INTO Units (Id, PropertyId, Name) VALUES (401, 301, 'Unit A'), (402, 302, 'Unit B');
            INSERT INTO Leases (Id, UnitId) VALUES (501, 401), (502, 402);
            """);
        var payments = new Mock<IPaymentService>(MockBehavior.Strict);
        var service = Service(db, payments.Object);
        long? conversationId = null;
        if (switchChat)
        {
            var switched = await service.ChatAsync(101, 201, new()
            {
                ClientRequestId = "round3-explicit-scope-switch", PropertyId = 301, ContextPropertyId = 301,
                ContextLeaseId = 501, Message = "Switch to Willow House."
            });
            Assert.True(switched.Success, switched.Message);
            Assert.Equal(302, switched.Data!.ConversationPropertyId);
            Assert.Equal(302, switched.Data.ResponseScope?.PropertyId);
            conversationId = switched.Data.ConversationId;
        }

        var draft = await service.ChatAsync(101, 201, new()
        {
            ClientRequestId = "round3-explicit-payment-property", ContextPropertyId = 301, ContextLeaseId = 501,
            ConversationId = conversationId,
            Message = switchChat ? "Record a $100 rent payment." : "Record a $100 rent payment for Willow House."
        });
        Assert.True(draft.Success, draft.Message);
        Assert.Equal(502, draft.Data!.RecordPaymentPreview?.LeaseId);
        Assert.Null(draft.Data.PendingConfirmation);

        var ready = await service.ChatAsync(101, 201, new()
        {
            ClientRequestId = "round3-draft-scope-date", ConversationId = draft.Data.ConversationId,
            ContextPropertyId = 301, ContextLeaseId = 501, Message = "today"
        });
        Assert.True(ready.Success, ready.Message);
        Assert.Equal(502, ready.Data!.RecordPaymentPreview?.LeaseId);
        Assert.Equal(302, ready.Data.RecordPaymentPreview?.PropertyId);
        Assert.NotNull(ready.Data.PendingConfirmation);
        if (switchChat)
        {
            var portfolio = await service.ChatAsync(101, 201, new()
            {
                ClientRequestId = "round3-switch-back-to-portfolio", ConversationId = ready.Data.ConversationId,
                ContextPropertyId = 301, ContextLeaseId = 501, Message = "Switch to all properties."
            });
            Assert.True(portfolio.Success, portfolio.Message);
            Assert.Null(portfolio.Data!.ConversationPropertyId);
            Assert.Null(Assert.IsType<WrenResponseScopeDto>(portfolio.Data.ResponseScope).PropertyId);
            Assert.True(portfolio.Data.DraftsDiscarded);
            Assert.Equal("declined", await db.WrenActionConfirmations.AsNoTracking().Select(action => action.Status).SingleAsync());
        }
        payments.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpdatePayment_MissingTargetThenFields_PreservesDraftUntilConfirmation()
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageProperties = 1, CanManageBilling = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            CREATE TABLE Leases (Id INTEGER PRIMARY KEY, UnitId INTEGER NOT NULL, Name TEXT, IsDeleted INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE Payments (Id INTEGER PRIMARY KEY, LeaseId INTEGER NOT NULL, PropertyId INTEGER NOT NULL, OrganizationId INTEGER,
                Amount DECIMAL NOT NULL, PaymentDate TEXT NOT NULL, Reference TEXT, Method TEXT, Status TEXT NOT NULL,
                CreatedByUserId INTEGER, FeeId INTEGER, DepositId INTEGER, StripePaymentIntentId TEXT, StripeChargeId TEXT);
            ALTER TABLE Properties ADD COLUMN LandlordId INTEGER;
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode, LandlordId)
                VALUES (301, 101, 0, 'Shannon House', '1317 Shannonhouse Dr', 'Charlotte', 'NC', '28215', 201);
            INSERT INTO Units (Id, PropertyId, Name) VALUES (401, 301, 'Unit A');
            INSERT INTO Leases (Id, UnitId, IsDeleted) VALUES (501, 401, 0);
            INSERT INTO Payments (Id, LeaseId, PropertyId, OrganizationId, Amount, PaymentDate, Reference, Method, Status, CreatedByUserId)
            VALUES (601, 501, 301, 101, 1200, '2026-12-01', 'Check 1', 'Manual Entry', 'Completed', 201);
            """);
        var payments = new Mock<IPaymentService>(MockBehavior.Strict);
        var service = Service(db, payments.Object);

        var target = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-update-target-{Guid.NewGuid():N}", ContextPropertyId = 301,
            Message = "Update a payment."
        });
        Assert.True(target.Success, target.Message);
        Assert.Contains("which payment", target.Data!.Content, StringComparison.OrdinalIgnoreCase);

        var fields = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-update-fields-{Guid.NewGuid():N}", ConversationId = target.Data.ConversationId,
            ContextPropertyId = 301, Message = "Payment 601"
        });
        Assert.True(fields.Success, fields.Message);
        Assert.Contains("what should I change", fields.Data!.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Null(fields.Data.PendingConfirmation);

        var preview = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-update-preview-{Guid.NewGuid():N}", ConversationId = target.Data.ConversationId,
            ContextPropertyId = 301, Message = "$1,300"
        });
        Assert.True(preview.Success, preview.Message);
        Assert.NotNull(preview.Data!.PendingConfirmation);
        Assert.Contains("1,300", preview.Data.Content, StringComparison.Ordinal);
        payments.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RecordPayment_ForActiveLease_ResolvesTheVerifiedActiveLeaseAndPreviewsBeforeRecording()
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageProperties = 1, CanManageBilling = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            CREATE TABLE Leases (Id INTEGER PRIMARY KEY, UnitId INTEGER NOT NULL, Name TEXT, IsDeleted INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1);
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode)
                VALUES (301, 101, 0, 'Shannon House', '1317 Shannonhouse Dr', 'Charlotte', 'NC', '28215');
            INSERT INTO Units (Id, PropertyId, Name) VALUES (401, 301, 'Unit A'), (402, 301, 'Unit B');
            INSERT INTO Leases (Id, UnitId, Name, IsDeleted, IsActive) VALUES (501, 401, 'Prior lease', 0, 0), (502, 402, 'Current lease', 0, 1);
            """);
        var payments = new Mock<IPaymentService>(MockBehavior.Strict);
        var service = Service(db, payments.Object);

        var result = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-active-lease-{Guid.NewGuid():N}", ContextPropertyId = 301,
            Message = "Record a $1,200 rent payment for the active lease today."
        });

        Assert.True(result.Success, result.Message);
        var preview = Assert.IsType<WrenRecordPaymentPreviewDto>(result.Data!.RecordPaymentPreview);
        Assert.Equal(502, preview.LeaseId);
        Assert.True(preview.IsReadyForConfirmation);
        Assert.NotNull(result.Data.PendingConfirmation);
        payments.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteLatestPayment_UsesScopedMostRecentPaymentAndRequiresConfirmation()
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageProperties = 1, CanManageBilling = 1
            WHERE OrganizationId = 101 AND UserId = 201;
            CREATE TABLE Leases (Id INTEGER PRIMARY KEY, UnitId INTEGER NOT NULL, Name TEXT, IsDeleted INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE Payments (Id INTEGER PRIMARY KEY, LeaseId INTEGER NOT NULL, PropertyId INTEGER NOT NULL, OrganizationId INTEGER,
                Amount DECIMAL NOT NULL, PaymentDate TEXT NOT NULL, Reference TEXT, Method TEXT, Status TEXT NOT NULL,
                CreatedByUserId INTEGER, FeeId INTEGER, DepositId INTEGER, StripePaymentIntentId TEXT, StripeChargeId TEXT);
            ALTER TABLE Properties ADD COLUMN LandlordId INTEGER;
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode, LandlordId)
                VALUES (301, 101, 0, 'Shannon House', '1317 Shannonhouse Dr', 'Charlotte', 'NC', '28215', 201);
            INSERT INTO Units (Id, PropertyId, Name) VALUES (401, 301, 'Unit A');
            INSERT INTO Leases (Id, UnitId, IsDeleted, IsActive) VALUES (501, 401, 0, 1);
            INSERT INTO Payments (Id, LeaseId, PropertyId, OrganizationId, Amount, PaymentDate, Reference, Method, Status, CreatedByUserId)
            VALUES (601, 501, 301, 101, 1200, '2026-11-01', 'Check 1', 'Manual Entry', 'Completed', 201),
                   (602, 501, 301, 101, 1300, '2026-12-01', 'Check 2', 'Manual Entry', 'Completed', 201);
            """);
        var payments = new Mock<IPaymentService>(MockBehavior.Strict);
        var service = Service(db, payments.Object);

        var result = await service.ChatAsync(101, 201, new WrenChatRequestDto
        {
            ClientRequestId = $"payment-latest-delete-{Guid.NewGuid():N}", ContextPropertyId = 301,
            Message = "Delete the latest payment."
        });

        Assert.True(result.Success, result.Message);
        Assert.Contains("payment 602", result.Data!.Content, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(result.Data.PendingConfirmation);
        payments.VerifyNoOtherCalls();
    }

    private static AICopilotService Service(DataContext db, IPaymentService payments) => new(
        Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
        Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
        Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
        Mock.Of<IUserRepository>(), db, Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance,
        Mock.Of<IRentCollectionService>(MockBehavior.Strict), null, null, payments);
}
