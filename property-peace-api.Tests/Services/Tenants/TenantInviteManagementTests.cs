using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Tenant;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.Tenants;
using brownstone_hub_api.Repositories.Users;
using brownstone_hub_api.Services.EmailService;
using brownstone_hub_api.Services.NotificationService;
using brownstone_hub_api.Services.TenantInviteService;
using brownstone_hub_api.Tests.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;
using Xunit;

namespace brownstone_hub_api.Tests.Services.Tenants;

public sealed class TenantInviteManagementTests
{
    private const long OrganizationId = 10;
    private const long OwnerId = 20;
    private const long TenantId = 30;
    private const string CurrentEmail = "new@example.com";

    [Fact]
    public async Task SendInvite_AfterEmailChangeCreatesInviteForTheCurrentAddress()
    {
        await using var context = DbContextFactory.Create();
        await SeedTenantAsync(context);
        var service = CreateService(context, deliversEmail: true);

        var response = await service.CreateInvite(
            new AddTenantInviteDto { TenantId = TenantId, Email = CurrentEmail }, OwnerId, OrganizationId);

        Assert.True(response.Success, response.Message);
        Assert.Equal(CurrentEmail, response.Data!.Email);
        Assert.Empty(response.Data.InviteToken);
        Assert.Contains(context.TenantInvites, invite => invite.Id == response.Data.Id && invite.Email == CurrentEmail);
    }

    [Fact]
    public async Task ResendInvite_WhenDeliveryFailsRetainsTheOriginalLink()
    {
        await using var context = DbContextFactory.Create();
        await SeedTenantAsync(context, inviteEmail: CurrentEmail);
        var service = CreateService(context, deliversEmail: false);

        var response = await service.ResendInvite(1, OwnerId, OrganizationId);

        Assert.Equal(502, response.StatusCode);
        Assert.Equal("original-link", Assert.Single(context.TenantInvites).InviteToken);
    }

    [Fact]
    public async Task ResendInvite_WhenDeliverySucceedsReplacesTheOriginalLink()
    {
        await using var context = DbContextFactory.Create();
        await SeedTenantAsync(context, inviteEmail: CurrentEmail);
        var service = CreateService(context, deliversEmail: true);

        var response = await service.ResendInvite(1, OwnerId, OrganizationId);

        Assert.True(response.Success, response.Message);
        var replacement = Assert.Single(context.TenantInvites);
        Assert.Equal(CurrentEmail, replacement.Email);
        Assert.NotEqual(1L, replacement.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidateInvite_DistinguishesExistingAccountsFromTenantRecords(bool accountExists)
    {
        await using var context = DbContextFactory.Create();
        await SeedTenantAsync(context, inviteEmail: CurrentEmail);
        var service = CreateService(context, deliversEmail: false, accountExists);

        var response = await service.ValidateInviteToken("original-link");

        Assert.True(response.Data!.IsValid);
        Assert.Null(response.Data.Tenant!.UserId);
        var json = JsonSerializer.SerializeToElement(response.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(accountExists, json.GetProperty("hasExistingAccount").GetBoolean());
    }

    private static async Task SeedTenantAsync(DataContext context, string inviteEmail = "old@example.com")
    {
        context.AddRange(
            new User { Id = OwnerId, FirstName = "Property", LastName = "Owner", Email = "owner@example.com", PasswordHash = [1] },
            new Organization { Id = OrganizationId, Name = "Property Management" },
            new OrganizationMember { Id = 1, OrganizationId = OrganizationId, UserId = OwnerId, Role = "Owner" },
            new Tenant { Id = TenantId, OrganizationId = OrganizationId, Firstname = "Current", Lastname = "Tenant", Email = CurrentEmail },
            new TenantInvite
            {
                Id = 1, TenantId = TenantId, OrganizationId = OrganizationId, CreatedBy = OwnerId,
                Email = inviteEmail, InviteToken = "original-link", ExpiresAt = DateTime.UtcNow.AddDays(1)
            });
        await context.SaveChangesAsync();
    }

    private static TenantInviteService CreateService(DataContext context, bool deliversEmail, bool accountExists = false)
    {
        var mapper = MapperFactory.Create();
        var email = new Mock<IEmailService>();
        email.Setup(service => service.SendEmailAsync(CurrentEmail, It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(deliversEmail);
        var users = new Mock<IUserRepository>();
        users.Setup(repository => repository.UserExists(CurrentEmail)).ReturnsAsync(accountExists);
        return new TenantInviteService(
            new TenantInviteRepository(context, mapper, NullLogger<TenantInviteRepository>.Instance),
            new TenantRepository(context, mapper), users.Object, context,
            new ConfigurationBuilder().Build(), email.Object, Mock.Of<INotificationService>(),
            NullLogger<TenantInviteService>.Instance);
    }
}
