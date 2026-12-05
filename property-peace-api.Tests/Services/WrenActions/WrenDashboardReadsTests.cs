using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.RentCollection;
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
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenDashboardReadsTests
{
    private const long OrganizationId = 71;

    [Fact]
    public async Task DashboardRead_UsesTheCanonicalCollectionSummaryAndItemizesCashNotAppliedToTheMonth()
    {
        await using var db = Db();
        var collection = Collection(organizationId: OrganizationId, propertyId: null);
        var service = Service(db, collection.Object);

        var response = await service.TryBuildDashboardReadTurnAsync(OrganizationId, null, new DateTime(2026, 12, 5),
            "Why does December scheduled rent differ from cash received on the dashboard?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$4,529.03").And.Contain("$2,166.00").And.Contain("$1,000.00")
            .And.Contain("$1,166.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Posted cash not applied" && metric.Value == "1166.00");
        response.DashboardReconciliation.Should().NotBeNull();
        response.DashboardReconciliation!.CashReceipts.Should().HaveCount(5);
        response.DashboardReconciliation.CashReceipts.Should().Contain(item => item.Title == "Test QA House · Deposit · Dec 4" &&
            item.Value == "$100.00 received → $0.00 applied");
        response.DashboardReconciliation.CashReceipts.Should().Contain(item => item.Title == "Test QA House · Rent · Dec 4" &&
            item.Value == "$1,005.00 received → $1,000.00 applied");
        response.DashboardReconciliation.CashReceipts.Should().Contain(item => item.Title == "Test QA House · Deposit · Dec 20" &&
            item.Value == "$10.00 received → $0.00 applied");
        response.Sources.Should().ContainSingle(source => source.Kind == "dashboard" && source.WorkflowRoute == "/landlord/dashboard");
        response.DashboardReconciliation.ScheduledRent.Should().HaveCount(5);
        response.DashboardReconciliation.ScheduledRent.Should().Contain(item => item.Title == "123 Main St · Unit 1" &&
            item.Value == "$0.00 rent roll → $329.03 scheduled");
        collection.Verify(source => source.GetRentCollection(OrganizationId, null, null, true, new DateTime(2026, 12, 1)), Times.Once);
    }

    [Fact]
    public async Task DashboardRead_PassesTheResolvedPropertyScopeToTheCanonicalCollectionSummary()
    {
        await using var db = Db();
        const long propertyId = 155;
        var collection = Collection(OrganizationId, propertyId);
        var service = Service(db, collection.Object);

        var response = await service.TryBuildDashboardReadTurnAsync(OrganizationId, propertyId, new DateTime(2026, 12, 5),
            "Show the dashboard rent overview for December.", CancellationToken.None);

        response!.Content.Should().Contain("December 2026 dashboard rent overview");
        collection.Verify(source => source.GetRentCollection(OrganizationId, propertyId, null, true, new DateTime(2026, 12, 1)), Times.Once);
    }

    [Fact]
    public async Task DashboardRead_DoesNotClaimDashboardDataForAnUnrelatedPrompt()
    {
        await using var db = Db();
        var collection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        var service = Service(db, collection.Object);

        var response = await service.TryBuildDashboardReadTurnAsync(OrganizationId, null, new DateTime(2026, 12, 5),
            "What maintenance is high priority?", CancellationToken.None);

        response.Should().BeNull();
        collection.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DashboardRead_DoesNotCaptureTheExistingRentCollectionStatusQuestion()
    {
        await using var db = Db();
        var collection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        var service = Service(db, collection.Object);

        var response = await service.TryBuildDashboardReadTurnAsync(OrganizationId, null, new DateTime(2026, 12, 5),
            "What is my rent collection status?", CancellationToken.None);

        response.Should().BeNull();
        collection.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Open the dashboard.")]
    [InlineData("Show me the dashboard")]
    [InlineData("Update the dashboard cash totals")]
    public async Task DashboardRead_DoesNotCaptureDashboardNavigation(string input)
    {
        await using var db = Db();
        var collection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        var service = Service(db, collection.Object);

        var response = await service.TryBuildDashboardReadTurnAsync(OrganizationId, null, new DateTime(2026, 12, 5),
            input, CancellationToken.None);

        response.Should().BeNull();
        collection.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DashboardRead_RecognizesScheduledVersusCashWithoutTheWordRent()
    {
        await using var db = Db();
        var collection = Collection(OrganizationId, null);
        var service = Service(db, collection.Object);

        var response = await service.TryBuildDashboardReadTurnAsync(OrganizationId, null, new DateTime(2026, 12, 5),
            "Why does December scheduled differ from cash received?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$4,529.03").And.Contain("$2,166.00");
        collection.Verify(source => source.GetRentCollection(OrganizationId, null, null, true, new DateTime(2026, 12, 1)), Times.Once);
    }

    [Fact]
    public async Task Chat_DashboardReadRequiresBothManagerPermissionsAndHidesHistoryAfterRoleChange()
    {
        await using var db = Db();
        db.Organizations.Add(new Organization { Id = OrganizationId, Name = "Portfolio", IsActive = true });
        db.Users.Add(new User { Id = 81, FirstName = "Landlord", Email = "landlord@example.test" });
        var member = new OrganizationMember { OrganizationId = OrganizationId, UserId = 81, Role = "Manager", IsActive = true };
        db.OrganizationMembers.Add(member);
        await db.SaveChangesAsync();
        var collection = Collection(OrganizationId, null);
        var service = Service(db, collection.Object);

        var answer = await service.ChatAsync(OrganizationId, 81, new()
        {
            ClientRequestId = "wren-dashboard-manager",
            Message = "Why does December 2026 scheduled rent differ from cash received on the dashboard?"
        });

        answer.Success.Should().BeTrue(answer.Message);
        answer.Data!.Content.Should().Contain("$4,529.03").And.Contain("$2,166.00").And.Contain("$1,000.00")
            .And.Contain("$1,166.00");
        answer.Data.Sources.Should().ContainSingle(source => source.Kind == "dashboard" &&
            source.WorkflowRoute == "/landlord/dashboard");

        member.Role = "Viewer";
        await db.SaveChangesAsync();
        var history = await service.GetConversationAsync(OrganizationId, 81, answer.Data.ConversationId);
        history.Success.Should().BeTrue(history.Message);
        history.Data!.Messages.Should().NotContain(message => message.Content.Contains("$4,529.03"));

        var denied = await service.ChatAsync(OrganizationId, 81, new()
        {
            ClientRequestId = "wren-dashboard-viewer",
            Message = "Why does December 2026 scheduled rent differ from cash received on the dashboard?"
        });
        denied.Data!.Content.Should().Contain("owner or manager access").And.NotContain("$4,529.03");
        collection.Verify(source => source.GetRentCollection(OrganizationId, null, null, true, new DateTime(2026, 12, 1)), Times.Once);
    }

    private static Mock<IRentCollectionService> Collection(long organizationId, long? propertyId)
    {
        var collection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        collection.Setup(source => source.GetRentCollection(organizationId, propertyId, null, true, new DateTime(2026, 12, 1)))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new()
            {
                Summary = new()
                {
                    Period = "2026-12",
                    ExpectedThisMonth = 4_529.03m,
                    CashReceivedThisMonth = 2_166m,
                    CollectedThisMonth = 1_000m,
                    ScheduledRentBreakdown =
                    [
                        new() { LeaseId = 246, PropertyName = "123 Main St", UnitName = "Unit 1", CurrentRentRoll = 0m, ScheduledRent = 329.03m },
                        new() { LeaseId = 247, PropertyName = "Test QA House", CurrentRentRoll = 1_000m, ScheduledRent = 1_000m },
                        new() { LeaseId = 248, PropertyName = "Test QA House", UnitName = "Unit 2", CurrentRentRoll = 1_000m, ScheduledRent = 1_000m },
                        new() { LeaseId = 249, PropertyName = "Test QA House", UnitName = "Unit 3", CurrentRentRoll = 1_000m, ScheduledRent = 1_000m },
                        new() { LeaseId = 250, PropertyName = "Test QA House", UnitName = "Unit 4", CurrentRentRoll = 1_200m, ScheduledRent = 1_200m }
                    ],
                    CashReceiptBreakdown =
                    [
                        new() { PaymentId = 1, PropertyName = "Test QA House", Type = "Rent", PaymentDate = new DateTime(2026, 12, 4), Amount = 1_005m, AppliedToScheduledRent = 1_000m },
                        new() { PaymentId = 2, PropertyName = "Test QA House", Type = "Rent", PaymentDate = new DateTime(2026, 12, 4), Amount = 351m, AppliedToScheduledRent = 0m },
                        new() { PaymentId = 3, PropertyName = "Test QA House", Type = "Deposit", PaymentDate = new DateTime(2026, 12, 4), Amount = 100m, AppliedToScheduledRent = 0m },
                        new() { PaymentId = 4, PropertyName = "Test QA House", Type = "Rent", PaymentDate = new DateTime(2026, 12, 10), Amount = 700m, AppliedToScheduledRent = 0m },
                        new() { PaymentId = 5, PropertyName = "Test QA House", Type = "Deposit", PaymentDate = new DateTime(2026, 12, 20), Amount = 10m, AppliedToScheduledRent = 0m }
                    ]
                }
            }));
        return collection;
    }

    private static DataContext Db() => new(new DbContextOptionsBuilder<DataContext>()
        .UseInMemoryDatabase($"wren-dashboard-{Guid.NewGuid()}", options => options.EnableNullChecks(false)).Options);

    private static AICopilotService Service(DataContext db, IRentCollectionService rentCollection) => new(
        Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(), Mock.Of<IPaymentRepository>(),
        Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(), Mock.Of<IChecklistRepository>(),
        Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(), Mock.Of<IUserRepository>(), db,
        Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance, rentCollection);
}
