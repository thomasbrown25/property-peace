using brownstone_hub_api.Data;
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

    private static AICopilotService CreateService(ITenantRepository tenants, ILeaseRepository leases, long organizationId)
    {
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        properties.Setup(repository => repository.GetPropertiesByOrganizationId(organizationId)).ReturnsAsync([]);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(organizationId)).ReturnsAsync([]);
        var maintenance = new Mock<IMaintenanceRequestRepository>(MockBehavior.Strict);
        maintenance.Setup(repository => repository.GetCurrentMaintenanceByOrganizationId(organizationId)).ReturnsAsync([]);
        var applications = new Mock<IApplicationRepository>(MockBehavior.Strict);
        applications.Setup(repository => repository.GetApplicationsByOrganizationId(organizationId)).ReturnsAsync([]);
        var conversations = new Mock<IConversationRepository>(MockBehavior.Strict);
        conversations.Setup(repository => repository.GetConversationsByOrganizationId(organizationId, false, null)).ReturnsAsync([]);
        var suppressions = new Mock<IActionSuppressionService>(MockBehavior.Strict);
        suppressions.Setup(service => service.CleanupExpiredSuppressions(organizationId)).ReturnsAsync(0);
        suppressions.Setup(service => service.CleanupResolvedIssues(organizationId)).ReturnsAsync(0);
        suppressions.Setup(service => service.GetActiveSuppressionsByOrganization(organizationId)).ReturnsAsync([]);
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetCurrentUser()).ReturnsAsync((brownstone_hub_api.Dtos.User.LoadUserDto?)null);
        var checklists = new Mock<IChecklistRepository>(MockBehavior.Strict);
        checklists.Setup(repository => repository.GetChecklistsByLeaseId(11)).ReturnsAsync([]);
        var database = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase($"organization-summary-count-{Guid.NewGuid()}").Options);

        return new AICopilotService(properties.Object, tenants, leases, payments.Object, maintenance.Object, applications.Object,
            checklists.Object, conversations.Object, suppressions.Object, users.Object, database,
            Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance, Mock.Of<IRentCollectionService>());
    }
}
