using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.ActionSuppression;
using brownstone_hub_api.Dtos.Application;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.MaintenanceRequest;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Dtos.Property;
using brownstone_hub_api.Dtos.Tenant;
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
using brownstone_hub_api.Services.RentCollectionService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class OrganizationSummaryTenantCountTests
{
    [Fact]
    public async Task GetOrganizationSummary_IncludesCurrentOverdueInstallmentsAndExcludesRentInGrace()
    {
        const long organizationId = 101;
        var today = DateTime.Today;
        var currentMonth = new DateTime(today.Year, today.Month, 1);
        var lastOverdueMonth = today.Day == 1 ? currentMonth.AddMonths(-1) : currentMonth;

        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(repository => repository.GetLeasesByOrganizationId(organizationId, true)).ReturnsAsync(
        [
            MonthlyLease(11, "Arbors", lastOverdueMonth.AddMonths(-2), today.AddYears(1), 1500m),
            MonthlyLease(12, "Test house", lastOverdueMonth, today.AddYears(1), 1200m),
            MonthlyLease(13, "Oak Place", currentMonth.AddMonths(-1), today.AddYears(1), 1200m,
                graceDays: today.Day - 1)
        ]);
        var service = CreateService(Mock.Of<ITenantRepository>(), leases.Object, organizationId,
        [
            new LoadPaymentDto { LeaseId = 12, Amount = 700m, Status = "Completed", PaymentDate = lastOverdueMonth }
        ]);

        var result = await service.GetOrganizationSummary(organizationId);

        Assert.True(result.Success, result.Message);
        var overdue = result.Data!.RentStatus.Overdue.ToDictionary(row => row.PropertyName);
        Assert.Equal(4500m, overdue["Arbors"].Amount);
        Assert.Equal((today - lastOverdueMonth.AddMonths(-2)).Days, overdue["Arbors"].DaysOverdue);
        Assert.Equal(500m, overdue["Test house"].Amount);
        Assert.Equal(1200m, overdue["Oak Place"].Amount);
        Assert.Equal(6200m, overdue.Values.Sum(row => row.Amount));
    }

    [Fact]
    public async Task GetOrganizationSummary_ShowsOlderArrearsOnCurrentDueDateDespiteReminderSuppression()
    {
        const long organizationId = 101;
        var today = DateTime.Today;
        var priorMonth = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
        var lease = MonthlyLease(11, "Oak Place", priorMonth, today.AddYears(1), 1200m);
        lease.RentDueDay = today.Day;
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(repository => repository.GetLeasesByOrganizationId(organizationId, true)).ReturnsAsync([lease]);
        var service = CreateService(Mock.Of<ITenantRepository>(), leases.Object, organizationId,
        [
            new LoadPaymentDto { LeaseId = lease.Id, Amount = 1200m, Status = "Processing", PaymentDate = today }
        ],
        [
            new LoadActionSuppressionDto { ActionType = "sendAIFollowUp_OverdueRent", EntityId = lease.Id }
        ]);

        var result = await service.GetOrganizationSummary(organizationId);

        Assert.True(result.Success, result.Message);
        var overdue = Assert.Single(result.Data!.RentStatus.Overdue);
        Assert.Equal(lease.Id, overdue.LeaseId);
        Assert.Equal(1200m, overdue.Amount);
        Assert.Equal((today - priorMonth.AddDays(Math.Min(today.Day, DateTime.DaysInMonth(priorMonth.Year, priorMonth.Month)) - 1)).Days,
            overdue.DaysOverdue);
    }

    [Fact]
    public async Task GetOrganizationSummary_ReportsAllNonDeletedDirectoryTenants_SeparatelyFromOperationalTenantList()
    {
        const long organizationId = 101;
        var tenants = new Mock<ITenantRepository>(MockBehavior.Strict);
        tenants.Setup(repository => repository.GetTenantCountByOrganizationId(organizationId)).ReturnsAsync(6);

        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(repository => repository.GetLeasesByOrganizationId(organizationId, true)).ReturnsAsync(
        [
            new LoadLeaseDto
            {
                Id = 11, OrganizationId = organizationId, IsActive = true,
                StartDate = DateTime.Today.AddMonths(-1), EndDate = DateTime.Today.AddMonths(11), RentAmount = 1000m, RentDueDay = 1,
                Tenants = [new() { Id = 1 }, new() { Id = 2 }, new() { Id = 3 }]
            },
            new LoadLeaseDto
            {
                Id = 12, OrganizationId = organizationId, IsActive = true,
                Tenants = [new() { Id = 4 }, new() { Id = 5 }, new() { Id = 6 }]
            }
        ]);

        var service = CreateService(tenants.Object, leases.Object, organizationId);

        var result = await service.GetOrganizationSummary(organizationId);

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(3, result.Data.Tenants.Count);
        using var summaryJson = JsonDocument.Parse(JsonSerializer.Serialize(result.Data, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        }));
        Assert.Equal(6, summaryJson.RootElement.GetProperty("tenantCount").GetInt32());
        tenants.Verify(repository => repository.GetTenantCountByOrganizationId(organizationId), Times.Once);
    }

    private static LoadLeaseDto MonthlyLease(long id, string propertyName, DateTime start, DateTime end, decimal rent,
        int graceDays = 0) => new()
    {
        Id = id,
        PropertyName = propertyName,
        StartDate = start,
        EndDate = end,
        RentAmount = rent,
        RentDueDay = 1,
        Fees = graceDays > 0 ? [new LeaseFeeDto { IsLateFee = true, AppliedAfterDays = graceDays }] : []
    };

    private static AICopilotService CreateService(ITenantRepository tenants, ILeaseRepository leases, long organizationId,
        List<LoadPaymentDto>? rentPayments = null, List<LoadActionSuppressionDto>? activeSuppressions = null)
    {
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        properties.Setup(repository => repository.GetPropertiesByOrganizationId(organizationId)).ReturnsAsync([]);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(organizationId)).ReturnsAsync(rentPayments ?? []);
        var maintenance = new Mock<IMaintenanceRequestRepository>(MockBehavior.Strict);
        maintenance.Setup(repository => repository.GetCurrentMaintenanceByOrganizationId(organizationId)).ReturnsAsync([]);
        var applications = new Mock<IApplicationRepository>(MockBehavior.Strict);
        applications.Setup(repository => repository.GetApplicationsByOrganizationId(organizationId)).ReturnsAsync([]);
        var conversations = new Mock<IConversationRepository>(MockBehavior.Strict);
        conversations.Setup(repository => repository.GetConversationsByOrganizationId(organizationId, false, null)).ReturnsAsync([]);
        var suppressions = new Mock<IActionSuppressionService>(MockBehavior.Strict);
        suppressions.Setup(service => service.CleanupExpiredSuppressions(organizationId)).ReturnsAsync(0);
        suppressions.Setup(service => service.CleanupResolvedIssues(organizationId)).ReturnsAsync(0);
        suppressions.Setup(service => service.GetActiveSuppressionsByOrganization(organizationId)).ReturnsAsync(activeSuppressions ?? []);
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetCurrentUser()).ReturnsAsync((brownstone_hub_api.Dtos.User.LoadUserDto?)null);
        var checklists = new Mock<IChecklistRepository>(MockBehavior.Strict);
        checklists.Setup(repository => repository.GetChecklistsByLeaseId(It.IsAny<long>())).ReturnsAsync([]);
        var database = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase($"organization-summary-count-{Guid.NewGuid()}").Options);

        return new AICopilotService(properties.Object, tenants, leases, payments.Object, maintenance.Object, applications.Object,
            checklists.Object, conversations.Object, suppressions.Object, users.Object, database,
            Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance, Mock.Of<IRentCollectionService>());
    }
}
