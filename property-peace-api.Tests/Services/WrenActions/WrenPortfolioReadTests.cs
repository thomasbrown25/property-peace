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

public sealed class WrenPortfolioReadTests
{
    private const long OrganizationId = 401;
    private const long UserId = 402;

    [Theory]
    [InlineData("Give me a summary of my portfolio.", "8 properties", "12 units", "$4,200", "$6,200", "6 open", "4 properties without an active lease")]
    [InlineData("anything I should worry about?", "$6,200", "Burst pipe", "Willow House", "4 properties without an active lease")]
    [InlineData("What's going on with my properties?", "$6,200", "Burst pipe", "Willow House", "4 properties without an active lease")]
    [InlineData("What is my total monthly rent roll?", "$4,200")]
    [InlineData("What is my average rent?", "$1,050")]
    [InlineData("What is my total overdue rent as a percentage of my monthly rent roll?", "147.6%", "$6,200", "$4,200")]
    [InlineData("How many leases expire in the next 90 days?", "1 lease", "Willow House")]
    [InlineData("Show leases expiring in the next 60 days.", "1 lease", "Willow House")]
    [InlineData("Summarize my open maintenance.", "6 open")]
    [InlineData("Which properties have open maintenance?", "6 open", "748 Sample Pickering Dr", "268 Fixture Avenue", "Sample QA House")]
    [InlineData("Which tenants have not paid?", "$6,200", "Devon Example")]
    [InlineData("List my overdue tenants with amounts.", "$6,200", "Devon Example")]
    [InlineData("Which leases are overdue and by how much?", "$6,200")]
    public async Task Chat_UsesAuthoritativePortfolioFacts(string prompt, params string[] expected)
    {
        await using var db = await SeedPortfolioAsync();
        var service = CreateService(db);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-grounding-test",
            Message = prompt,
            ClientTimeZone = "Etc/UTC"
        });

        result.Success.Should().BeTrue(result.Message);
        var response = result.Data!;
        var answer = string.Join(" ", new[] { response.Content }
            .Concat(response.Items.Select(row => $"{row.Title} {row.Detail} {row.Value}")));
        foreach (var value in expected)
            answer.Should().Contain(value);
        answer.Should().NotContain("[ADDRESS]").And.NotContain("[PERSON]").And.NotContain("Other organization");
        if (prompt.StartsWith("Show leases expiring", StringComparison.Ordinal))
            response.Navigation!.Route.Should().Be("/landlord/leases?view=renewals&days=60");
        if (prompt == "Which tenants have not paid?")
        {
            response.Items.Should().ContainSingle(row => row.Detail.Contains("Devon Example") && row.Value == "$1,200")
                .And.Contain(row => row.Detail.Contains("No tenant name on file") && row.Value == "$4,500")
                .And.Contain(row => row.Detail.Contains("No tenant name on file") && row.Value == "$500");
            response.Content.Should().Contain("Devon Example").And.NotContain("Devon  Example");
        }
    }

    [Fact]
    public async Task Chat_UrgentMaintenanceQuickQuestionUsesTheDisplayedPortfolioScope()
    {
        await using var db = await SeedPortfolioAsync();
        var service = CreateService(db);
        var property = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "maintenance-quick-property", Message = "Tell me about Sample QA House."
        });
        property.Success.Should().BeTrue(property.Message);
        property.Data!.ResponseScope!.PropertyId.Should().Be(517);
        property.Data.ConversationPropertyId.Should().BeNull();

        var quickQuestion = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "maintenance-quick-summary", ConversationId = property.Data.ConversationId,
            ContextPropertyId = 517, Message = "Summarize urgent maintenance."
        });
        var freeText = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "maintenance-free-text", ConversationId = property.Data.ConversationId,
            Message = "What urgent maintenance needs my attention?"
        });

        quickQuestion.Success.Should().BeTrue(quickQuestion.Message);
        quickQuestion.Data!.Content.Should().ContainAll("2 urgent maintenance requests", "MR-93", "MR-95", "Burst pipe");
        quickQuestion.Data.ResponseScope.Should().NotBeNull();
        quickQuestion.Data.ResponseScope!.PropertyId.Should().BeNull();
        freeText.Data!.Content.Should().Be(quickQuestion.Data.Content);

        var scoped = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "maintenance-pinned-summary", PropertyId = 517, Message = "Summarize urgent maintenance."
        });
        scoped.Data!.ResponseScope!.PropertyId.Should().Be(517);
        scoped.Data.Content.Should().Contain("no urgent maintenance requests").And.NotContain("MR-93");
    }

    [Theory]
    [InlineData("Switch back to all properties.")]
    [InlineData("Please switch my scope back to my whole portfolio.")]
    [InlineData("Reset this chat's scope.")]
    public async Task Chat_SwitchesBackToThePortfolioWithinTheSameChat(string command)
    {
        await using var db = await SeedPortfolioAsync();
        var service = CreateService(db);
        var pinned = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "return-to-portfolio-start", Message = "Switch my scope to Willow House only."
        });
        pinned.Data!.ConversationPropertyId.Should().Be(516);
        var switched = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "return-to-portfolio-switch", ConversationId = pinned.Data.ConversationId, Message = command
        });

        switched.Data!.ConversationId.Should().Be(pinned.Data.ConversationId);
        switched.Data.ConversationPropertyId.Should().BeNull();
        switched.Data.Content.Should().Be("This chat now uses all your properties.");
        var overdue = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "return-to-portfolio-overdue", ConversationId = pinned.Data.ConversationId,
            Message = "How much rent is overdue?"
        });
        overdue.Data!.Content.Should().ContainAll("Across all your properties", "$6,200");
    }

    [Fact]
    public async Task Chat_GeneralRentReportsReturnToThePortfolioAfterVisitingAProperty()
    {
        await using var db = await SeedPortfolioAsync();
        var service = CreateService(db);
        var property = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-scope-open-first", Message = "Tell me about Sample QA House."
        });
        property.Success.Should().BeTrue(property.Message);
        property.Data!.ResponseScope!.PropertyId.Should().Be(517);

        var relative = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-scope-explicit-followup", ConversationId = property.Data!.ConversationId,
            ClientTimeZone = "Etc/UTC", Message = "What is the monthly rent roll for that property?"
        });
        relative.Success.Should().BeTrue(relative.Message);
        relative.Data!.Content.Should().ContainAll("Sample QA House", "$1,000", "1 currently leased unit");

        var overdue = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-scope-overdue", ConversationId = property.Data!.ConversationId,
            ContextPropertyId = 517, Message = "How much rent is overdue?"
        });
        overdue.Success.Should().BeTrue(overdue.Message);
        overdue.Data!.Content.Should().ContainAll("Across all your properties", "$6,200");
        overdue.Data.ResponseScope.Should().NotBeNull();
        overdue.Data.ResponseScope!.PropertyId.Should().BeNull();

        var named = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-scope-other", ConversationId = property.Data.ConversationId,
            Message = "Tell me about 798 Fixture Maple Street."
        });
        named.Success.Should().BeTrue(named.Message);
        var roll = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-scope-rent-roll", ConversationId = property.Data.ConversationId,
            ContextPropertyId = 517, ClientTimeZone = "Etc/UTC", Message = "What is my total monthly rent roll?"
        });
        roll.Success.Should().BeTrue(roll.Message);
        roll.Data!.Content.Should().ContainAll("across all your properties", "$4,200", "4 currently leased units");
        roll.Data.ResponseScope.Should().NotBeNull();
        roll.Data.ResponseScope!.PropertyId.Should().BeNull();

        var history = await service.GetConversationAsync(OrganizationId, UserId, property.Data.ConversationId);
        history.Data!.Messages.Last().ResponseScope.Should().NotBeNull();
        history.Data.Messages.Last().ResponseScope!.PropertyId.Should().BeNull();
    }

    [Theory]
    [InlineData("What maintenance is high priority?")]
    [InlineData("Show high-priority maintenance requests.")]
    public async Task Chat_HighPriorityMaintenanceCountsOnlyOpenHighPriorityRowsAndUsesAppReferences(string prompt)
    {
        await using var db = await SeedPortfolioAsync();
        var request = await db.MaintenanceRequests.SingleAsync(request => request.Id == 93);
        request.OrderNumber = "MR-2026-0018";
        await db.SaveChangesAsync();

        var result = await CreateService(db).ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-high-priority-maintenance", Message = prompt
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().ContainAll("2 urgent maintenance requests", "high priority");
        result.Data.Items.Should().HaveCount(2).And.OnlyContain(item => item.Detail.Contains("Burst pipe"));
        result.Data.Items.Select(item => item.Detail).Should().Contain(detail => detail.Contains("MR-93"))
            .And.Contain(detail => detail.Contains("MR-95")).And.NotContain(detail => detail.Contains("MR-2026"));
    }

    [Fact]
    public async Task Chat_OpenMaintenanceStatesTheUrgentCountInTheProse()
    {
        await using var db = await SeedPortfolioAsync();

        var result = await CreateService(db).ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-open-maintenance-urgent-count",
            Message = "Summarize my open maintenance."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().ContainAll("6 open maintenance requests", "2 urgent maintenance requests")
            .And.NotContain("22 matching requests");
    }

    [Fact]
    public async Task Chat_RiskQuestionRanksActionableIssuesInPriorityOrder()
    {
        await using var db = await SeedPortfolioAsync();
        var result = await CreateService(db).ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-risk-priority-order",
            Message = "Is there anything I should worry about?",
            ClientTimeZone = "Etc/UTC"
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.ConversationTitle.Should().Be("Portfolio risks");
        var lines = result.Data.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Should().SatisfyRespectively(
            overdue => overdue.Should().StartWith("1. Overdue rent").And.Contain("$6,200"),
            maintenance => maintenance.Should().StartWith("2. Urgent maintenance").And.ContainAll("Burst pipe", "MR-93", "MR-95"),
            renewal => renewal.Should().StartWith("3. Upcoming renewal").And.Contain("Willow House"),
            vacancy => vacancy.Should().StartWith("4. Vacancies").And.Contain("4 properties without an active lease"));
    }

    [Fact]
    public async Task Chat_RiskSummaryDisclosesUnavailableRentInsteadOfGivingAllClear()
    {
        await using var db = await SeedPortfolioAsync();
        var result = await CreateService(db, rentAvailable: false).ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-risk-rent-unavailable",
            Message = "Anything I should worry about?"
        });

        result.Data!.Content.Should().Contain("couldn’t check overdue rent").And.Contain("Burst pipe");
    }

    [Fact]
    public async Task Chat_TenantDirectoryListsNamesWithoutReturningUnrequestedContactDetails()
    {
        await using var db = await SeedPortfolioAsync();
        var result = await CreateService(db).ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-tenant-directory",
            Message = "List all my tenants."
        });

        result.Data!.Items.Select(item => item.Title).Should().BeEquivalentTo(
            ["Jane Fixture", "Devon Example", "Robert Fixture", "Sarah Sample", "Test Tenant One", "Test Tenant Two"]);
        result.Data.Items.Should().NotContain(item => item.Detail.Contains("@example.test"));
    }

    [Fact]
    public async Task Chat_UsesDisplayedPropertyOrderAndCarriesTheSelectedPropertyIntoTheRentFollowUp()
    {
        await using var db = await SeedPortfolioAsync();
        var service = CreateService(db);
        var overview = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-overview-before-followup", Message = "Give me a summary of my portfolio."
        });
        overview.Data!.Items.Should().Contain(item => item.Title == "798 Fixture Maple Street" && item.Value == "$500");
        var secondCard = overview.Data.Items[1];

        var detail = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-select-second-property", ConversationId = overview.Data.ConversationId,
            Message = "And what about the second one?"
        });
        detail.Data!.Content.Should().Contain(secondCard.Title).And.Contain(secondCard.Value!);

        var rent = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-second-property-rent", ConversationId = overview.Data.ConversationId,
            Message = "How much is that per month?"
        });
        rent.Data!.Content.Should().Contain(secondCard.Title).And.Contain(secondCard.Value!);
    }

    [Fact]
    public async Task Chat_ChecksNamedPropertyScheduleAndMaintainsGreetingSupportInTheSameConversation()
    {
        await using var db = await SeedPortfolioAsync();
        db.LeaseTransitionChecklists.AddRange(
            new LeaseTransitionChecklist { Id = 701, OrganizationId = OrganizationId, LandlordId = UserId, PropertyId = 516,
                RequestId = "shannon-upcoming", HandoffPickupAt = DateTimeOffset.UtcNow.AddDays(2) },
            new LeaseTransitionChecklist { Id = 702, OrganizationId = OrganizationId, LandlordId = UserId, PropertyId = 516,
                RequestId = "shannon-past", HandoffPickupAt = DateTimeOffset.UtcNow.AddDays(-2) },
            new LeaseTransitionChecklist { Id = 703, OrganizationId = OrganizationId, LandlordId = UserId, PropertyId = 517,
                RequestId = "qa-upcoming", HandoffPickupAt = DateTimeOffset.UtcNow.AddDays(2) });
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "shannon-checklist-schedule", Message = "Do I have any checklists coming up or scheduled for Willow House?"
        });
        result.Success.Should().BeTrue(result.Message);
        result.Data!.Items.Should().ContainSingle().Which.Detail.Should().Contain("#701");
        result.Data.Content.Should().Contain("Willow House");

        var greeting = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "shannon-checklist-greeting", ConversationId = result.Data.ConversationId, Message = "Hello"
        });
        greeting.Data!.Content.Should().Be("Hi! How can I help you today?");
    }

    private static async Task<DataContext> SeedPortfolioAsync()
    {
        var db = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase($"wren-portfolio-{Guid.NewGuid()}", options => options.EnableNullChecks(false)).Options);
        var today = DateTime.UtcNow.Date;
        db.Organizations.Add(new Organization { Id = OrganizationId, Name = "Portfolio", IsActive = true });
        db.Users.Add(new User { Id = UserId, FirstName = "Wren", Email = "wren@example.test" });
        db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = OrganizationId, UserId = UserId, Role = "Viewer", IsActive = true
        });
        var names = new[] { "172 Example Lane", "268 Fixture Avenue", "2052 Demo Arbors Dr", "748 Sample Pickering Dr",
            "798 Fixture Maple Street", "Demo Apartments", "Willow House", "Sample QA House" };
        for (var i = 0; i < names.Length; i++)
        {
            var propertyId = 510L + i;
            db.Properties.Add(new Property { Id = propertyId, Name = names[i], OrganizationId = OrganizationId, LandlordId = UserId });
            for (var unit = 1; unit <= (i is 0 or 5 ? 3 : 1); unit++)
                db.Units.Add(new Unit { Id = propertyId * 10 + unit, Name = $"Unit {unit}", PropertyId = propertyId, OrganizationId = OrganizationId });
        }
        db.Properties.Add(new Property { Id = 600, Name = "Other organization", OrganizationId = 999, LandlordId = UserId });
        db.Units.Add(new Unit { Id = 6001, PropertyId = 600, Name = "Other unit" });
        db.Leases.AddRange(Lease(243, 512, 1500, -150, 180), Lease(245, 514, 500, -3, 360),
            Lease(136, 516, 1200, -300, 59), Lease(244, 517, 1000, -3, 360),
            Lease(246, 510, 600, -50, -1), Lease(247, 511, 400, 5, 366));

        var tenants = new[] { ("Jane", "Fixture"), ("Devon", "Example"), ("Robert", "Fixture"), ("Sarah", "Sample"),
            ("Test", "Tenant One"), ("Test", "Tenant Two") };
        for (var i = 0; i < tenants.Length; i++)
            db.Tenants.Add(new Tenant { Id = 900 + i, OrganizationId = OrganizationId, Firstname = tenants[i].Item1,
                Lastname = tenants[i].Item2, Email = $"tenant{i}@example.test" });
        db.Tenants.Add(new Tenant { Id = 999, OrganizationId = 999, Firstname = "Other", Lastname = "organization" });

        db.MaintenanceRequests.AddRange(
            Repair(93, 513, "Burst pipe under the house", EMaintenanceStatus.Reported, EMaintenancePriority.High),
            Repair(95, 513, "Burst pipe under the house", EMaintenanceStatus.Assigned, EMaintenancePriority.High),
            Repair(96, 517, "Leaky faucet", EMaintenanceStatus.Reported), Repair(97, 517, "Dripping tap", EMaintenanceStatus.Reported),
            Repair(98, 511, "Loose door knob", EMaintenanceStatus.Reported), Repair(99, 511, "Loose door knob", EMaintenanceStatus.Reported),
            Repair(100, 515, "Old lock", EMaintenanceStatus.Resolved, EMaintenancePriority.High),
            Repair(101, 515, "Old window", EMaintenanceStatus.Cancelled));
        await db.SaveChangesAsync();
        return db;

        Lease Lease(long id, long property, decimal rent, int start, int end) => new()
        {
            Id = id, UnitId = property * 10 + 1, OrganizationId = OrganizationId, RentAmount = rent,
            IsActive = true, StartDate = today.AddDays(start), EndDate = today.AddDays(end)
        };

        static MaintenanceRequest Repair(long id, long property, string title, EMaintenanceStatus status,
            EMaintenancePriority priority = EMaintenancePriority.Medium) => new()
        {
            Id = id, OrganizationId = OrganizationId, PropertyId = property, Title = title,
            Status = status, Priority = priority, OrderNumber = $"MR-{id}"
        };
    }

    private static AICopilotService CreateService(DataContext db, bool rentAvailable = true)
    {
        var records = new List<RentRecordDto>
        {
            new() { LeaseId = 243, PropertyId = 512, PropertyName = "2052 Demo Arbors Dr", OverdueAmount = 4500, RentDueIsOverdue = true },
            new() { LeaseId = 245, PropertyId = 514, PropertyName = "798 Fixture Maple Street", OverdueAmount = 500, RentDueIsOverdue = true },
            new() { LeaseId = 136, PropertyId = 516, PropertyName = "Willow House", OverdueAmount = 1200, RentDueIsOverdue = true,
                Tenants = [new() { Firstname = " Devon ", Lastname = " Example " }] }
        };
        var rent = new Mock<IRentCollectionService>(MockBehavior.Strict);
        rent.Setup(service => service.GetRentCollection(OrganizationId, null, null, true, null))
            .ReturnsAsync(rentAvailable ? ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new() { RentRecords = records })
                : ServiceResponse<RentCollectionResponseDto>.CreateError("Unavailable"));
        rent.Setup(service => service.GetRentCollection(OrganizationId, It.IsAny<long>(), null, true, null))
            .ReturnsAsync((long _, long? propertyId, string? _, bool _, long? _) => ServiceResponse<RentCollectionResponseDto>
                .CreateSuccess(new() { RentRecords = records.Where(row => row.PropertyId == propertyId).ToList() }));
        return new AICopilotService(Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, new Mock<IOpenAIService>(MockBehavior.Strict).Object,
            NullLogger<AICopilotService>.Instance, rent.Object);
    }
}
