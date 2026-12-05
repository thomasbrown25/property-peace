using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Dtos.RentCollection;
using brownstone_hub_api.Dtos.Tenant;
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
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.RentCollectionService;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenOverdueTenantFollowUpTests
{
    private const long OrganizationId = 401;
    private const long UserId = 402;
    private const string RecentLateRentQuestion = "Want me to check which tenants on active leases paid rent late in the past few months?";

    [Theory]
    [InlineData("How much rent is overdue at Shannon House Property?", "$1,200")]
    [InlineData("Give me a quick portfolio summary.", "$5,700")]
    public async Task Chat_OverdueFollowUpByStreetAddress_ReusesRentCollectionWithoutChangingTheChatScope(string priorQuestion, string priorTotal)
    {
        await using var db = Db();
        SeedAuthority(db);
        const long shannon = 403;
        const long arbors = 404;
        db.Properties.AddRange(
            new Property { Id = shannon, OrganizationId = OrganizationId, Name = "Shannon House Property" },
            new Property { Id = arbors, OrganizationId = OrganizationId, Name = "Arbors House", StreetAddress = "2325 W Arbors Dr" });
        await db.SaveChangesAsync();
        var rent = new Mock<IRentCollectionService>(MockBehavior.Strict);
        var shannonRent = new RentRecordDto { PropertyId = shannon, PropertyName = "Shannon House Property", RentDueIsOverdue = true, OverdueAmount = 1200m };
        var arborsRent = new RentRecordDto { PropertyId = arbors, PropertyName = "Arbors House", RentDueIsOverdue = true, OverdueAmount = 4500m };
        rent.Setup(source => source.GetRentCollection(OrganizationId, null, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new() { RentRecords = [shannonRent, arborsRent] }));
        rent.Setup(source => source.GetRentCollection(OrganizationId, shannon, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new() { RentRecords = [shannonRent] }));
        rent.Setup(source => source.GetRentCollection(OrganizationId, arbors, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new() { RentRecords = [arborsRent] }));
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(repository => repository.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(
            [new() { Id = shannon, OrganizationId = OrganizationId, Name = "Shannon House Property" }]);
        var service = Service(db, Mock.Of<ILeaseRepository>(), Mock.Of<IPaymentRepository>(), model.Object, rent.Object,
            propertyRepository: properties.Object);

        var initial = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "overdue-address-first", Message = priorQuestion
        });
        initial.Success.Should().BeTrue(initial.Message);
        initial.Data!.Content.Should().Contain(priorTotal);

        var followUp = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "overdue-address-follow-up", ConversationId = initial.Data.ConversationId,
            Message = "And at 2325 W Arbors Dr?"
        });
        followUp.Success.Should().BeTrue(followUp.Message);
        followUp.Data!.Content.Should().Contain("$4,500");
        followUp.Data.Navigation.Should().BeNull();
        followUp.Data.ResponseScope!.PropertyId.Should().Be(arbors);
        followUp.Data.ConversationPropertyId.Should().BeNull();
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_WhichTenantsAreBehindOnRent_AnswersDirectlyWhenNoneAreOverdue()
    {
        await using var db = Db();
        SeedAuthority(db);
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var rentCollection = RentCollection(null);
        var service = Service(db, leases.Object, payments.Object, model.Object, rentCollection.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "no-overdue-tenants",
            Message = "Which tenants are behind on rent?"
        });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Be("Across all your properties, none of your tenants are behind on rent.");
        result.Data.FollowUpQuestion.Should().Be(RecentLateRentQuestion);
        result.Data.Items.Should().BeEmpty();
        rentCollection.Verify(source => source.GetRentCollection(OrganizationId, null, null, true, null), Times.Once);
        leases.VerifyNoOtherCalls();
        payments.VerifyNoOtherCalls();
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_AcceptingLateRentFollowUp_ReportsLatePaidPeriodsInTheChatProperty()
    {
        await using var db = Db();
        SeedAuthority(db);
        const long propertyId = 403;
        db.Properties.Add(new Property { Id = propertyId, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Edgemont" });
        await db.SaveChangesAsync();

        var today = DateTime.UtcNow.Date;
        var currentMonth = new DateTime(today.Year, today.Month, 1);
        var priorMonth = currentMonth.AddMonths(-1);
        LoadLeaseDto Lease(long id, long property, string firstName) => new()
        {
            Id = id, OrganizationId = OrganizationId, PropertyId = property, PropertyName = "Maple Court",
            IsActive = true, StartDate = priorMonth, EndDate = currentMonth.AddYears(1), RentAmount = 1250m,
            RentFrequency = "Monthly", RentDueDay = 1,
            Tenants = [new() { Firstname = firstName, Lastname = "Tenant" }]
        };

        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, false))
            .ReturnsAsync([Lease(77, propertyId, "Jordan"), Lease(78, propertyId + 1, "Riley"), Lease(79, propertyId, "Sam")]);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        payments.Setup(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId))
            .ReturnsAsync(new[] { 77, 78, 79 }.SelectMany(id => new LoadPaymentDto[]
            {
                new() { LeaseId = id, Amount = 1250m, Status = "completed", PaymentDate = id == 79 ? priorMonth : priorMonth.AddDays(5) },
                new() { LeaseId = id, Amount = 1250m, Status = "completed", PaymentDate = currentMonth }
            }).ToList());
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var rentCollection = RentCollection(propertyId);
        var service = Service(db, leases.Object, payments.Object, model.Object, rentCollection.Object);

        var first = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "late-rent-offer", Message = "Which tenants are behind on rent?", PropertyId = propertyId
        });
        first.Success.Should().BeTrue();
        first.Data!.Content.Should().Be("Edgemont has no tenants behind on rent right now.");
        first.Data.FollowUpQuestion.Should().Be(RecentLateRentQuestion);

        var accepted = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "late-rent-accept", ConversationId = first.Data.ConversationId, Message = "Yes"
        });

        accepted.Success.Should().BeTrue();
        accepted.Data!.Items.Should().ContainSingle().Which.Title.Should().Be("Jordan Tenant");
        accepted.Data.FollowUpQuestion.Should().BeNull();
        rentCollection.Verify(source => source.GetRentCollection(OrganizationId, propertyId, null, true, null), Times.Once);
        leases.Verify(repository => repository.GetLeasesByOrganizationId(OrganizationId, false), Times.Once);
        payments.Verify(repository => repository.GetLifetimeRentPaymentsByOrganizationId(OrganizationId), Times.Once);
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_PropertyOverdueRent_ListsTenants_AndFollowUpReturnsTheirContactsWithoutModelInference()
    {
        await using var db = Db();
        SeedAuthority(db);
        const long propertyId = 403;
        db.Properties.Add(new Property { Id = propertyId, OrganizationId = OrganizationId, LandlordId = UserId });
        await db.SaveChangesAsync();

        var overdueRecord = new RentRecordDto
        {
            LeaseId = 77,
            PropertyId = propertyId,
            PropertyName = "10 Maple Street",
            UnitName = "Unit 1",
            RentDueIsOverdue = true,
            OverdueAmount = 2500m,
            Tenants =
            [
                new LoadTenantDto
                {
                    Id = 501,
                    Firstname = "Jordan",
                    Lastname = "Lee",
                    Email = "jordan.lee@example.test",
                    PhoneNumber = "312-555-0198",
                    IsActive = true
                },
                new LoadTenantDto
                {
                    Id = 502,
                    Firstname = "Casey",
                    Lastname = "Morgan",
                    Email = "casey.morgan@example.test",
                    PhoneNumber = null,
                    IsActive = true
                }
            ]
        };
        var paidRecord = new RentRecordDto
        {
            LeaseId = 79,
            PropertyId = propertyId,
            PropertyName = "10 Maple Street",
            UnitName = "Unit 2",
            Tenants = [new() { Id = 504, Firstname = "Paid", Lastname = "Tenant" }]
        };

        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var rentCollection = RentCollection(propertyId, overdueRecord, paidRecord);
        var service = Service(db, leases.Object, payments.Object, model.Object, rentCollection.Object);

        var overdue = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "overdue-tenant-context-001",
            Message = "Which tenants are behind on rent?",
            PropertyId = propertyId
        });
        overdue.Success.Should().BeTrue();
        overdue.Data!.ConversationTitle.Should().Be("Tenants with overdue rent");
        overdue.Data.Content.Should().ContainAll("Jordan Lee", "Casey Morgan");
        overdue.Data.FollowUpQuestion.Should().Be("Want me to help prioritize the overdue balances?");
        overdue.Data.Content.Should().NotContainAny("Paid Tenant", "jordan.lee@example.test", "312-555-0198");
        overdue.Data.Items.Should().ContainSingle().Which.Detail.Should().ContainAll("Jordan Lee", "Casey Morgan");
        overdue.Data.Sources.Should().ContainSingle(source => source.Kind == "rent-collection");
        var tenant = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "overdue-tenant-followup-001",
            ConversationId = overdue.Data!.ConversationId,
            Message = "who is the tenant for this lease"
        });

        tenant.Success.Should().BeTrue();
        tenant.Data!.Content.Should().ContainAll(
            "Jordan Lee", "jordan.lee@example.test", "312-555-0198",
            "Casey Morgan", "casey.morgan@example.test");
        tenant.Data.Content.Should().NotContain("[PERSON]").And.NotContain("[EMAIL]").And.NotContain("[PHONE]");
        tenant.Data.Content.Should().NotContain("Paid Tenant");
        tenant.Data.Items.Should().HaveCount(2);
        tenant.Data.Sources.Should().ContainSingle(source => source.Kind == "rent-collection");
        rentCollection.Verify(source => source.GetRentCollection(OrganizationId, propertyId, null, true, null), Times.Exactly(2));
        leases.VerifyNoOtherCalls();
        payments.VerifyNoOtherCalls();
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_TenantQuestionAfterUnmarkedOverdueMetadata_DoesNotRevealTenantData()
    {
        await using var db = Db();
        SeedAuthority(db);
        var conversation = new WrenConversation
        {
            OrganizationId = OrganizationId,
            UserId = UserId,
            Title = "General rent question",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            Messages =
            [
                new WrenMessage
                {
                    Role = "user",
                    Content = "I was reading about overdue rent.",
                    CreatedAt = DateTime.UtcNow.AddSeconds(-1)
                },
                new WrenMessage
                {
                    Role = "assistant",
                    Content = "1 lease has overdue rent.",
                    ResponseJson = System.Text.Json.JsonSerializer.Serialize(new WrenChatResponseDto
                    {
                        Content = "1 lease has overdue rent.",
                        ActivityLabel = "Rent status",
                        ActivityStatus = "1 overdue lease",
                        Sources = [new WrenSourceDto { Kind = "rent-payments", Label = "Rent payments" }]
                    }),
                    CreatedAt = DateTime.UtcNow
                }
            ]
        };
        db.WrenConversations.Add(conversation);
        db.SaveChanges();

        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(service => service.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                AnswerWithoutOrganizationData = true
            }));
        model.Setup(service => service.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "Which tenant or lease do you mean?",
                ActivityLabel = "Tenant inquiry"
            }));
        var service = Service(db, leases.Object, payments.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "tenant-no-authoritative-overdue-001",
            ConversationId = conversation.Id,
            Message = "who is the tenant"
        });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Be("Which tenant or lease do you mean?");
        leases.VerifyNoOtherCalls();
        payments.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_DraftMessageToNamedTenant_PreservesTheFactsAndNeverCreatesASendConfirmation()
    {
        await using var db = Db();
        SeedAuthority(db, manager: true);
        const long propertyId = 403;
        db.Properties.Add(new Property { Id = propertyId, OrganizationId = OrganizationId, LandlordId = UserId });
        await db.SaveChangesAsync();
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(repository => repository.GetLeasesByOrganizationId(OrganizationId, false)).ReturnsAsync(
        [
            new LoadLeaseDto
            {
                Id = 77, OrganizationId = OrganizationId, PropertyId = propertyId, PropertyName = "Edgemont",
                IsActive = true, Tenants = [new() { Id = 501, Firstname = "Casey", Lastname = "Morgan", IsActive = true }]
            }
        ]);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, leases.Object, payments.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "draft-plumber-delay", PropertyId = propertyId,
            Message = "Hey Wren, draft a message to Casey saying the plumber is running late. Make it sound professional."
        });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().ContainAll("Casey", "plumber is running late", "Draft only");
        result.Data.Content.Should().NotContain("ETA");
        result.Data.Content.Should().Contain("Nothing was sent");
        result.Data.PendingConfirmation.Should().BeNull();
        leases.Verify(repository => repository.GetLeasesByOrganizationId(OrganizationId, false), Times.Once);
        payments.VerifyNoOtherCalls();
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Follow up with the Edgemont tenant about rent. Be nice about it, they're usually on time.", true)]
    [InlineData("Draft an email to the tenant at Edgemont about overdue rent.", false)]
    public async Task Chat_RentFollowUpWithMultipleEligibleTenants_ClarifiesWithoutDraftingOrSending(string prompt, bool usuallyOnTime)
    {
        await using var db = Db();
        SeedAuthority(db, manager: true);
        const long propertyId = 403;
        db.Properties.Add(new Property { Id = propertyId, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Edgemont" });
        await db.SaveChangesAsync();
        var records = new[]
        {
            new RentRecordDto { LeaseId = 77, PropertyId = propertyId, PropertyName = "Edgemont", UnitName = "1", RentDueIsOverdue = true,
                OverdueAmount = 100m, Tenants = [new() { Id = 501, Firstname = "Casey", Lastname = "Morgan", IsActive = true }] },
            new RentRecordDto { LeaseId = 78, PropertyId = propertyId, PropertyName = "Edgemont", UnitName = "2", RentDueIsOverdue = true,
                OverdueAmount = 200m, Tenants = [new() { Id = 502, Firstname = "Riley", Lastname = "Jones", IsActive = true }] }
        };
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var rentCollection = RentCollection(propertyId, records);
        var sender = new Mock<IWrenTenantMessageSender>(MockBehavior.Strict);
        var service = Service(db, leases.Object, payments.Object, model.Object, rentCollection.Object, sender.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "rent-follow-up-ambiguous", PropertyId = propertyId,
            Message = prompt
        });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().ContainEquivalentOf("which tenant");
        result.Data.Content.Should().NotContain("Draft only");
        result.Data.PendingConfirmation.Should().BeNull();
        var selected = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "rent-follow-up-recipient-selected", ConversationId = result.Data.ConversationId,
            Message = "Casey Morgan"
        });
        selected.Success.Should().BeTrue();
        selected.Data!.TenantMessageDraft!.RecipientName.Should().Be("Casey Morgan");
        selected.Data.TenantMessageDraft.Message.Should().Contain("in overdue rent");
        if (usuallyOnTime) selected.Data.TenantMessageDraft.Message.Should().Contain("usually on time");
        selected.Data.PendingConfirmation.Should().BeNull();
        sender.VerifyNoOtherCalls();
        rentCollection.Verify(source => source.GetRentCollection(OrganizationId, propertyId, null, true, null), Times.Exactly(2));
        leases.VerifyNoOtherCalls();
        payments.VerifyNoOtherCalls();
        model.VerifyNoOtherCalls();
    }

    private static void SeedAuthority(DataContext db, bool manager = false)
    {
        db.Organizations.Add(new Organization { Id = OrganizationId, Name = "Org", IsActive = true });
        db.Users.Add(new User { Id = UserId, FirstName = "Wren", Email = "wren@example.test" });
        db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = OrganizationId,
            UserId = UserId,
            Role = manager ? "Manager" : "Viewer",
            CanManageLeases = manager,
            IsActive = true
        });
        db.SaveChanges();
    }

    private static DataContext Db() => new(new DbContextOptionsBuilder<DataContext>()
        .UseInMemoryDatabase($"wren-overdue-tenant-{Guid.NewGuid()}", options => options.EnableNullChecks(false)).Options);

    private static Mock<IRentCollectionService> RentCollection(long? propertyId, params RentRecordDto[] records)
    {
        var source = new Mock<IRentCollectionService>(MockBehavior.Strict);
        source.Setup(service => service.GetRentCollection(OrganizationId, propertyId, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new()
            {
                Summary = new() { Overdue = records.Sum(record => record.OverdueAmount) },
                RentRecords = records.ToList()
            }));
        return source;
    }

    private static AICopilotService Service(
        DataContext db,
        ILeaseRepository leases,
        IPaymentRepository payments,
        IOpenAIService model,
        IRentCollectionService? rentCollection = null,
        IWrenTenantMessageSender? tenantMessageSender = null,
        IPropertyRepository? propertyRepository = null)
    {
        return new AICopilotService(
            propertyRepository ?? Mock.Of<IPropertyRepository>(),
            Mock.Of<ITenantRepository>(),
            leases,
            payments,
            Mock.Of<IMaintenanceRequestRepository>(),
            Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(),
            Mock.Of<IConversationRepository>(),
            Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(),
            db,
            model,
            NullLogger<AICopilotService>.Instance,
            rentCollection ?? Mock.Of<IRentCollectionService>(MockBehavior.Strict), tenantMessageSender: tenantMessageSender);
    }
}
