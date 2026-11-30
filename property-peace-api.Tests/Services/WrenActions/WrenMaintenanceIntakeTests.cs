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
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.WrenActions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenMaintenanceIntakeTests
{
    private const long OrganizationId = 10;
    private const long OtherOrganizationId = 11;
    private const long UserId = 20;
    private const long ShannonHouseId = 40;
    private const long OtherPropertyId = 41;
    private const long SecondUnitId = 52;
    private static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("Create a maintenance request for Shannon House with a leaking kitchen sink.", null)]
    [InlineData("Create a maintenance request for this property with a leaking kitchen sink.", ShannonHouseId)]
    public async Task MaintenanceRequest_WithPropertyAndIssue_OffersOneConfirmationWithoutCreatingIt(string message, long? contextPropertyId)
    {
        await using var db = new DataContext(await SeedAsync());
        var service = Service(db);
        var request = new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-intake-draft-001",
            ContextPropertyId = contextPropertyId,
            Message = message,
            VoiceMode = true
        };

        var result = await service.ChatAsync(OrganizationId, UserId, request);
        var replay = await service.ChatAsync(OrganizationId, UserId, request);

        result.Success.Should().BeTrue();
        replay.Success.Should().BeTrue();
        var response = result.Data!;
        response.VoiceReply.Should().ContainEquivalentOf("leaking kitchen sink");
        response.PendingConfirmation.Should().NotBeNull();
        replay.Data!.PendingConfirmation!.Id.Should().Be(response.PendingConfirmation!.Id);
        var payload = await AssertDraftAsync(db, response, expectedUnitId: null);
        payload.Description.Should().ContainEquivalentOf("leaking kitchen sink");
    }

    [Fact]
    public async Task MaintenanceRequest_UsesStoredIntakeAcrossTurnsWhenIssueIsSupplied()
    {
        var options = await SeedAsync();
        long conversationId;
        await using (var firstContext = new DataContext(options))
        {
            var first = await Service(firstContext).ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
            {
                ClientRequestId = "maintenance-intake-issue-001",
                Message = "Create a maintenance request for Shannon House."
            });

            first.Success.Should().BeTrue();
            first.Data!.PendingConfirmation.Should().BeNull();
            (first.Data.Content + first.Data.FollowUpQuestion).Should().Contain("?");
            (await firstContext.WrenActionConfirmations.AnyAsync()).Should().BeFalse();
            conversationId = first.Data.ConversationId;
        }

        await using var followUpContext = new DataContext(options);
        var followUp = await Service(followUpContext).ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-intake-issue-002",
            ConversationId = conversationId,
            Message = "The kitchen sink is leaking."
        });

        followUp.Success.Should().BeTrue();
        followUp.Data!.ConversationId.Should().Be(conversationId);
        var payload = await AssertDraftAsync(followUpContext, followUp.Data, expectedUnitId: null);
        payload.Description.Should().ContainEquivalentOf("kitchen sink is leaking");
    }

    [Theory]
    [InlineData("Unit 2", SecondUnitId)]
    [InlineData("The whole property", null)]
    public async Task MaintenanceRequest_AsksForUnitAndCarriesIssueIntoConfirmation(string scope, long? expectedUnitId)
    {
        var options = await SeedAsync(multipleUnits: true);
        long conversationId;
        await using (var firstContext = new DataContext(options))
        {
            var first = await Service(firstContext).ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
            {
                ClientRequestId = "maintenance-intake-unit-001",
                Message = "Create a maintenance request for Shannon House with a leaking kitchen sink."
            });

            first.Success.Should().BeTrue();
            first.Data!.PendingConfirmation.Should().BeNull();
            first.Data.Content.Should().ContainEquivalentOf("unit");
            (await firstContext.WrenActionConfirmations.AnyAsync()).Should().BeFalse();
            conversationId = first.Data.ConversationId;
        }

        await using var followUpContext = new DataContext(options);
        var followUp = await Service(followUpContext).ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-intake-unit-002",
            ConversationId = conversationId,
            Message = scope
        });

        followUp.Success.Should().BeTrue();
        var payload = await AssertDraftAsync(followUpContext, followUp.Data!, expectedUnitId);
        payload.Description.Should().ContainEquivalentOf("leaking kitchen sink");
    }

    [Theory]
    [InlineData("Create a maintenance request for Outside House with a leaking kitchen sink.", null, null)]
    [InlineData("Create a maintenance request for Outside House with a leaking kitchen sink.", null, ShannonHouseId)]
    [InlineData("Create a maintenance request for Outside House with a leaking kitchen sink like the one at Shannon House.", null, ShannonHouseId)]
    [InlineData("Create a maintenance request for this property with a leaking kitchen sink.", OtherPropertyId, null)]
    [InlineData("Create a maintenance request for this property with a leaking kitchen sink.", null, OtherPropertyId)]
    [InlineData("Update the maintenance request for Shannon House to high priority.", null, null)]
    public async Task MaintenanceRequest_RejectsUnrelatedUpdatesAndCrossWorkspaceProperties(
        string message, long? propertyId, long? contextPropertyId)
    {
        await using var db = new DataContext(await SeedAsync());
        var result = await Service(db).ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-intake-boundary-001",
            PropertyId = propertyId,
            ContextPropertyId = contextPropertyId,
            Message = message
        });

        (result.Data?.PendingConfirmation).Should().BeNull();
        (await db.WrenActionConfirmations.AnyAsync()).Should().BeFalse();
        (await db.MaintenanceRequests.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task MaintenanceRequest_RequiresMaintenancePermissionBeforeOfferingConfirmation()
    {
        await using var db = new DataContext(await SeedAsync(canManageMaintenance: false));
        var result = await Service(db).ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-intake-permission-001",
            Message = "Create a maintenance request for Shannon House with a leaking kitchen sink."
        });

        (result.Data?.PendingConfirmation).Should().BeNull();
        (await db.WrenActionConfirmations.AnyAsync()).Should().BeFalse();
        (await db.MaintenanceRequests.AnyAsync()).Should().BeFalse();
    }

    private static async Task<CreateMaintenanceRequestDto> AssertDraftAsync(
        DataContext db, WrenChatResponseDto response, long? expectedUnitId)
    {
        response.PendingConfirmation.Should().NotBeNull();
        var preview = string.Join(" ", response.Items.SelectMany(item => new[] { item.Title, item.Detail, item.Value })
            .Append(response.Content).Append(response.PendingConfirmation!.Prompt));
        preview.Should().ContainEquivalentOf("Shannon House").And.ContainEquivalentOf("kitchen sink");
        var confirmation = (await db.WrenActionConfirmations.AsNoTracking().ToListAsync()).Should().ContainSingle().Subject;
        confirmation.Id.Should().BePositive().And.Be(response.PendingConfirmation!.Id);
        confirmation.Status.Should().BeEquivalentTo("pending");
        confirmation.ActionType.Should().Be(WrenActionTypes.CreateMaintenanceRequest);
        confirmation.OrganizationId.Should().Be(OrganizationId);
        confirmation.UserId.Should().Be(UserId);
        confirmation.ConversationId.Should().Be(response.ConversationId);
        var payload = JsonSerializer.Deserialize<CreateMaintenanceRequestDto>(confirmation.ActionPayloadJson, PayloadJsonOptions);
        payload.Should().NotBeNull();
        payload!.PropertyId.Should().Be(ShannonHouseId);
        payload.UnitId.Should().Be(expectedUnitId);
        (await db.MaintenanceRequests.AnyAsync()).Should().BeFalse();
        return payload;
    }

    private static async Task<DbContextOptions<DataContext>> SeedAsync(bool multipleUnits = false, bool canManageMaintenance = true)
    {
        var options = new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase($"wren-maintenance-intake-{Guid.NewGuid()}", builder => builder.EnableNullChecks(false))
            .Options;
        await using var db = new DataContext(options);
        db.Organizations.AddRange(
            new Organization { Id = OrganizationId, Name = "Local workshop", IsActive = true },
            new Organization { Id = OtherOrganizationId, Name = "Other workspace", IsActive = true });
        db.Users.Add(new User { Id = UserId, FirstName = "Landlord", Email = "maintenance-intake@example.test" });
        db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = OrganizationId,
            UserId = UserId,
            Role = "Manager",
            IsActive = true,
            CanManageMaintenance = canManageMaintenance
        });
        db.Properties.AddRange(
            new Property { Id = ShannonHouseId, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House Property" },
            new Property { Id = OtherPropertyId, OrganizationId = OtherOrganizationId, LandlordId = UserId, Name = "Outside House Property" });
        if (multipleUnits)
        {
            db.Units.AddRange(
                new Unit { Id = 51, OrganizationId = OrganizationId, PropertyId = ShannonHouseId, Name = "Unit 1" },
                new Unit { Id = SecondUnitId, OrganizationId = OrganizationId, PropertyId = ShannonHouseId, Name = "Unit 2" });
        }
        await db.SaveChangesAsync();
        return options;
    }

    private static AICopilotService Service(DataContext db) => new(
        Mock.Of<IPropertyRepository>(),
        Mock.Of<ITenantRepository>(),
        Mock.Of<ILeaseRepository>(),
        Mock.Of<IPaymentRepository>(),
        Mock.Of<IMaintenanceRequestRepository>(),
        Mock.Of<IApplicationRepository>(),
        Mock.Of<IChecklistRepository>(),
        Mock.Of<IConversationRepository>(),
        Mock.Of<IActionSuppressionService>(),
        Mock.Of<IUserRepository>(),
        db,
        new Mock<IOpenAIService>(MockBehavior.Strict).Object,
        NullLogger<AICopilotService>.Instance,
        Mock.Of<IRentCollectionService>(MockBehavior.Strict));
}
