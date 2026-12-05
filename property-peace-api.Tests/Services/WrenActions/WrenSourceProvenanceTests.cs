using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Dtos.Property;
using brownstone_hub_api.Dtos.RentCollection;
using brownstone_hub_api.Dtos.UserSetting;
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
using brownstone_hub_api.Utils;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenSourceProvenanceTests
{
    private const long OrganizationId = 810;
    private const long UserId = 820;

    [Theory]
    [InlineData("What can you do right now?", "Viewer", true, true, true, false)]
    [InlineData("How can you help me right now?", "Manager", true, false, true, false)]
    [InlineData("What can Wren AI actually do in this workspace?", "Manager", false, true, true, true)]
    [InlineData("What are your capabilities?", "Owner", false, false, true, true)]
    [InlineData("What can you do for me?", "Owner", false, false, false, false)]
    public async Task Chat_CapabilityQuestion_UsesCurrentPermissionsAndAvailableExecutors(string question, string role,
        bool canManageMaintenance, bool canManageBilling, bool hasExecutor, bool offersPayments)
    {
        await using var db = Db();
        SeedAuthority(db);
        var membership = await db.OrganizationMembers.SingleAsync();
        membership.Role = role;
        membership.CanManageMaintenance = canManageMaintenance;
        membership.CanManageBilling = canManageBilling;
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object,
            paymentService: Mock.Of<IPaymentService>(MockBehavior.Strict),
            maintenanceApi: Mock.Of<IMaintenanceRequestApiService>(MockBehavior.Strict),
            maintenanceCommands: hasExecutor ? Mock.Of<IMaintenanceCommandExecutor>(MockBehavior.Strict) : null);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "current-wren-capabilities", Message = question, VoiceMode = true
        });

        result.Success.Should().BeTrue(result.Message);
        var content = result.Data!.Content;
        content.Should().Contain("tenant contact details").And.Contain("open supported pages");
        content.Contains("create maintenance requests", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        content.Contains("record manual rent payments", StringComparison.OrdinalIgnoreCase).Should().Be(offersPayments);
        content.Contains("With your confirmation", StringComparison.OrdinalIgnoreCase).Should().Be(offersPayments);
        result.Data.VoiceReply.Should().Contain("tenant contact details");
        result.Data.PendingConfirmation.Should().BeNull();
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Do I have any late payments right now?", 1275, false, false)]
    [InlineData("Do I have any late payments right now?", 0, false, false)]
    [InlineData("any of them have overdue rent?", 1275, false, false)]
    [InlineData("Give me a status update on overdue rent.", 1275, false, false)]
    [InlineData("Is there any overdue rent for this property?", 1275, true, false)]
    [InlineData("Is rent overdue at 2325 W Arbors Dr?", 1275, false, true)]
    [InlineData("Does 2325 W Arbors Dr have overdue rent?", 1275, false, true)]
    [InlineData("How much rent is overdue for TEST QA House?", 5700, false, true, "TEST QA House")]
    [InlineData("How much rent is overdue for TEST QA House?", 0, false, true, "TEST QA House")]
    public async Task Chat_OverdueRentStatusRequest_UsesCanonicalRentCollection(
        string question, int overdueAmount, bool usePageProperty, bool namesProperty, string propertyName = "2325 W Arbors Dr")
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property
        {
            Id = 101,
            OrganizationId = OrganizationId,
            LandlordId = UserId,
            Name = propertyName,
            StreetAddress = "2325 W Arbors Dr"
        });
        db.SaveChanges();

        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        if (namesProperty)
            properties.Setup(repository => repository.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(
                [new() { Id = 101, OrganizationId = OrganizationId, Name = propertyName, StreetAddress = "2325 W Arbors Dr" }]);
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        long? scopedProperty = usePageProperty || namesProperty ? 101 : null;
        var rentCollection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        rentCollection.Setup(source => source.GetRentCollection(OrganizationId, scopedProperty, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new()
            {
                Summary = new() { Overdue = overdueAmount },
                RentRecords =
                [
                    new()
                    {
                        LeaseId = 501, PropertyId = 101, PropertyName = propertyName, UnitName = "Unit 1",
                        RentDue = Math.Max(1500m, overdueAmount), RentDueIsOverdue = overdueAmount > 0, OverdueAmount = overdueAmount
                    }
                ]
            }));
        var service = Service(db, properties.Object, model.Object, leases.Object, payments.Object, rentCollection.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto
            {
                ClientRequestId = "overdue-rent-status-001", Message = question,
                ContextPropertyId = usePageProperty ? scopedProperty : null, VoiceMode = true
            });

        result.Success.Should().BeTrue();
        var data = result.Data!;
        if (overdueAmount > 0)
        {
            var amount = "$" + overdueAmount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
            data.Content.Should().ContainAll(propertyName, amount);
            data.VoiceReply.Should().Contain(amount);
            data.Items.Should().ContainSingle(item => item.Title == propertyName && item.Value == amount);
        }
        else
        {
            if (scopedProperty.HasValue)
                data.Content.Should().Be($"{propertyName} has no overdue rent right now.");
            else
                data.Content.Should().Contain("have overdue rent right now");
            data.Content.Should().NotContain("$1,500");
            data.Items.Should().BeEmpty();
        }
        data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Overdue leases", Value = overdueAmount > 0 ? "1" : "0" });
        data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Total overdue", Value = $"{overdueAmount}.00", Money = true });
        data.Sources.Should().ContainSingle(source => source.Kind == "rent-collection" && source.WorkflowRoute == "/landlord/leases?view=overdue");
        if (scopedProperty.HasValue)
        {
            var reopened = await service.GetConversationAsync(OrganizationId, UserId, data.ConversationId);
            reopened.Data!.Messages.Last().Content.Should().Be(data.Content);
        }

        var membership = await db.OrganizationMembers.SingleAsync();
        membership.Role = "Unknown";
        await db.SaveChangesAsync();

        var restricted = await service.GetConversationAsync(OrganizationId, UserId, data.ConversationId);
        var restrictedReply = restricted.Data!.Messages.Last();
        restrictedReply.Content.Should().Be("This rent status is no longer available to you.");
        restrictedReply.Metrics.Should().BeEmpty();
        restrictedReply.Items.Should().BeEmpty();
        restrictedReply.Sources.Should().BeEmpty();

        var summaries = await service.ListConversationsAsync(OrganizationId, UserId);
        summaries.Data!.Single().LastMessagePreview.Should().Be("Rent status reply");

        rentCollection.Verify(source => source.GetRentCollection(OrganizationId, scopedProperty, null, true, null), Times.Once);
        model.VerifyNoOtherCalls();
        leases.VerifyNoOtherCalls();
        payments.VerifyNoOtherCalls();
        if (namesProperty) properties.Verify(repository => repository.GetPropertiesByOrganizationId(OrganizationId), Times.Once);
        properties.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_OverdueRentStatusRequest_WhenRentCollectionFailsDoesNotReportZero()
    {
        await using var db = Db();
        SeedAuthority(db);
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var rentCollection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        rentCollection.Setup(source => source.GetRentCollection(OrganizationId, null, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateError("Internal rent collection error", statusCode: 503));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object, leases.Object, payments.Object, rentCollection.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "overdue-rent-unavailable", Message = "Do I have any late payments right now?" });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Be("I couldn’t check Rent Collection right now. Try again in a moment.");
        result.Data.Metrics.Should().BeEmpty();
        result.Data.Sources.Should().BeEmpty();
        rentCollection.Verify(source => source.GetRentCollection(OrganizationId, null, null, true, null), Times.Once);
        model.VerifyNoOtherCalls();
        leases.VerifyNoOtherCalls();
        payments.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_NaturalRentCollectionStatus_UsesLedgerBalanceInsteadOfSummingPaymentReceipts()
    {
        await using var db = Db();
        SeedAuthority(db);
        var localToday = TimezoneHelper.GetLocalToday("America/New_York");
        var currentMonth = new DateTime(localToday.Year, localToday.Month, 1);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House Property" });
        db.Units.Add(new Unit { Id = 201, PropertyId = 101, Name = "Main" });
        db.Leases.Add(new Lease
        {
            Id = 501, OrganizationId = OrganizationId, UnitId = 201, StartDate = currentMonth.AddMonths(-1),
            EndDate = currentMonth.AddMonths(1).AddDays(-1), RentDueDay = 1, RentAmount = 1200m
        });
        db.Payments.AddRange(
            new Payment { Id = 301, OrganizationId = OrganizationId, PropertyId = 101, LeaseId = 501, Amount = 1210m, Status = "Completed", PaymentDate = currentMonth.AddDays(-1) },
            new Payment { Id = 302, OrganizationId = OrganizationId, PropertyId = 101, LeaseId = 501, Amount = 690m, Status = "Completed", PaymentDate = currentMonth.AddDays(6) },
            new Payment { Id = 303, OrganizationId = OrganizationId, PropertyId = 101, LeaseId = 501, Amount = 500m, Status = "Completed", PaymentDate = currentMonth.AddDays(6) });
        await db.SaveChangesAsync();

        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(
                It.Is<string>(prompt => prompt.Contains("\"rentCollectionStatus\"") && prompt.Contains("for this house")), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                RentCollectionStatus = true,
                Scopes = ["rent-payments"]
            }));
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetUserSettings(UserId)).ReturnsAsync(new SettingsDto { Timezone = "America/New_York" });
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object,
            users: users.Object);

        var opened = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "natural-rent-collection-open", Message = "Open Shannon House" });
        opened.Data!.Navigation!.Route.Should().Be("/landlord/property/101");

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "natural-rent-collection-status", ConversationId = opened.Data.ConversationId,
            Message = "MMM, yeah, give me a status on the rent collection for this house."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().ContainAll("rent was paid in full", "$1,200 applied", "$10 was credited before", "$1,190 came from");
        result.Data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Current rent due", Value = "0.00", Money = true });
        result.Data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Overdue rent", Value = "0.00", Money = true });
        result.Data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = $"From {currentMonth:MMMM} payments", Value = "1190.00", Money = true });
        result.Data.Sources.Should().ContainSingle(source => source.Kind == "lease-rent-ledger" && source.Label == "Lease ledger");
        model.Verify(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300), Times.Once);
        model.VerifyNoOtherCalls();
        users.VerifyAll();
    }

    [Fact]
    public async Task Chat_GeneralLateRentQuestion_RemainsConversationalInsteadOfReadingPortfolioStatus()
    {
        await using var db = Db();
        SeedAuthority(db);
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                AnswerWithoutOrganizationData = true
            }));
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "Late-rent tax treatment depends on the type of payment and your jurisdiction."
            }));
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "late-rent-guidance-001", Message = "Is late rent taxable income?" });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Contain("tax treatment");
        result.Data.Sources.Should().BeEmpty();
        model.Verify(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300), Times.Once);
        model.Verify(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800), Times.Once);
        properties.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_CasualGreeting_AnswersNaturallyWithoutLoadingOrganizationAnswerScopes()
    {
        await using var db = Db();
        SeedAuthority(db);
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "casual-greeting-001", Message = "yo" });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Be("Hey, what's up? How can I help you today?");
        result.Data.Sources.Should().BeEmpty();
        result.Data.Metrics.Should().BeEmpty();
        result.Data.Items.Should().BeEmpty();
        properties.VerifyNoOtherCalls();
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_LargePropertyList_BoundsDisplayedNamesButKeepsCompleteTotals()
    {
        await using var db = Db();
        SeedAuthority(db);
        var propertyRows = Enumerable.Range(1, WrenDataBoundary.MaxItems + 2)
            .Select(index => new LoadPropertyDto
            {
                Id = index,
                OrganizationId = OrganizationId,
                Name = $"Property {index}",
                Units = [new()]
            }).ToList();
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        properties.Setup(x => x.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(propertyRows);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                Scopes = ["portfolio"]
            }));
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "property-list-bounded-001", Message = "List my properties" });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Contain("You have 10 properties").And.Contain("first 8");
        result.Data.Content.Should().Contain("Property 8").And.NotContain("Property 9");
        result.Data.Items.Should().HaveCount(WrenDataBoundary.MaxItems);
        result.Data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Total Properties", Value = "10" });
        result.Data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Total Units", Value = "10" });
        model.Verify(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Theory]
    [InlineData("Generate an image of my building")]
    [InlineData("Produce a picture of the lobby")]
    [InlineData("Can you design an illustration for this listing?")]
    [InlineData("I need an image generated for Property 1")]
    [InlineData("Generate a photo of the lobby")]
    [InlineData("Create a graphic for this listing")]
    [InlineData("Render a thumbnail")]
    [InlineData("Draw a sketch of the building")]
    [InlineData("Make a logo for my organization")]
    [InlineData("Design a floor plan for Unit 2")]
    public async Task Chat_ImageGenerationRequest_ReturnsFriendlyUnavailableResponseWithoutCallingModelOrRepositories(string message)
    {
        await using var db = Db();
        SeedAuthority(db);
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "image-generation-001", Message = message });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Contain("can't generate images yet");
        properties.VerifyNoOtherCalls();
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_UnavailableImageRequest_RedactsOrganizationSubjectNameBeforePersistence()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Tenants.Add(new Tenant
        {
            OrganizationId = OrganizationId,
            Firstname = "Jane",
            Lastname = "Doe"
        });
        db.SaveChanges();
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto
            {
                ClientRequestId = "image-generation-pii-001",
                Message = "Generate an image of Jane Doe"
            });

        result.Success.Should().BeTrue();
        var persistedUserMessage = await db.WrenMessages.SingleAsync(message => message.Role == "user");
        persistedUserMessage.Content.Should().Contain("[PERSON]").And.NotContain("Jane Doe");
        model.VerifyNoOtherCalls();
        properties.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_PropertyListRequest_ReturnsAuthorizedPropertyNamesAndConsistentUnitCounts()
    {
        await using var db = Db();
        SeedAuthority(db);
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        properties.Setup(x => x.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(
        [
            new LoadPropertyDto
            {
                Id = 101,
                OrganizationId = OrganizationId,
                Name = "10 Maple Street",
                StreetAddress = "10 Private Road",
                Units = [new(), new()]
            },
            new LoadPropertyDto
            {
                Id = 102,
                OrganizationId = OrganizationId,
                Name = "Riverside Flats",
                StreetAddress = "20 Private Road",
                Units = [new(), new(), new()]
            }
        ]);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                Scopes = ["portfolio"]
            }));
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "property-list-names-001", Message = "Give me the list of properties I have" });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Be("You have 2 properties: 10 Maple Street and Riverside Flats.");
        result.Data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Total Properties", Value = "2" });
        result.Data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Total Units", Value = "5" });
        result.Data.Items.Should().BeEquivalentTo(
        [
            new WrenResultItemDto { Title = "10 Maple Street", Detail = "2 units" },
            new WrenResultItemDto { Title = "Riverside Flats", Detail = "3 units" }
        ], options => options.WithStrictOrdering());
        result.Data.Sources.Should().ContainSingle(source => source.Kind == "portfolio");
        model.Verify(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        properties.Verify(x => x.GetPropertiesByOrganizationId(OrganizationId), Times.Once);
        properties.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_SourcesAreDerivedFromActualScopedRead_NotModelOutput_AndPersistInMetadata()
    {
        await using var db = Db();
        SeedAuthority(db);
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        properties.Setup(x => x.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(
        [
            new LoadPropertyDto
            {
                Id = 987654321,
                OrganizationId = OrganizationId,
                Name = "Private Property Name",
                StreetAddress = "742 Evergreen Terrace"
            }
        ]);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                Scopes = ["portfolio"]
            }));
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "There is one property record.",
                Sources =
                [
                    new()
                    {
                        Kind = "urgent-messages",
                        Label = "Other Org Applicant Jane Doe at 1600 Pennsylvania Avenue",
                        WorkflowRoute = "javascript:alert(1)",
                        RecordReference = "987654321",
                        RetrievedAtUtc = DateTime.UnixEpoch
                    }
                ]
            }));
        var service = Service(db, properties.Object, model.Object);
        var before = DateTime.UtcNow;

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "source-provenance-001", Message = "Describe my rental unit layouts" });

        result.Success.Should().BeTrue();
        result.Data!.Sources.Should().ContainSingle();
        var source = result.Data.Sources.Single();
        source.Kind.Should().Be("portfolio");
        source.Label.Should().Be("Portfolio");
        source.WorkflowRoute.Should().Be("/landlord/properties");
        source.RecordReference.Should().BeNull();
        source.RetrievedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        source.RetrievedAtUtc.Should().BeOnOrAfter(before);
        JsonSerializer.Serialize(source).Should().NotContainAny("987654321", "Jane Doe", "Pennsylvania", "Evergreen", "Private Property");

        var loaded = await service.GetConversationAsync(OrganizationId, UserId, result.Data.ConversationId);
        loaded.Success.Should().BeTrue();
        loaded.Data!.Messages.Single(x => x.Role == "assistant").Sources.Should().BeEquivalentTo(result.Data.Sources);
        properties.Verify(x => x.GetPropertiesByOrganizationId(OrganizationId), Times.Once);
        properties.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Hey Wren, what’s the status on my Shannonhouse property?", true, null, true, "Shannon House Property", false, true)]
    [InlineData("Status update for Shannonhouse, please.", false, 102L, true, "Shannon House Property", false, true)]
    [InlineData("Can you give me a status update on this property?", true, 101L, true, "Shannon House Property", false, true)]
    [InlineData("Give me a status update on Shannonhouse property.", false, null, true, "Shannon House Property", false, true)]
    [InlineData("What’s the status on my Shannonhouse property?", false, null, false, "Shannon House Property", false, false)]
    [InlineData("Give me a status update on Edgemont", false, null, false, "Edgemont", true, true)]
    [InlineData("What’s the status on my Edgemont property?", false, null, false, "Edgemont", true, true)]
    public async Task Chat_PropertyStatusUpdate_ReadsOnlyTheRequestedProperty(string message, bool voiceMode,
        long? contextPropertyId, bool hasRecordedPayment, string propertyName, bool freshChat, bool hasScheduledRent)
    {
        await using var db = Db();
        SeedAuthority(db);
        (await db.OrganizationMembers.SingleAsync()).CanManageMaintenance = true;
        var target = new Property { Id = 101, OrganizationId = OrganizationId, Name = propertyName };
        var other = new Property { Id = 102, OrganizationId = OrganizationId, Name = "Other Property" };
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Existing chat" };
        db.Properties.AddRange(target, other);
        if (!freshChat) db.WrenConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.MaintenanceRequests.AddRange(
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = target.Id, Title = "Open sink repair", Status = EMaintenanceStatus.Assigned },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = target.Id, Title = "Completed roof work", Status = EMaintenanceStatus.Resolved },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = other.Id, Title = "Other property repair", Status = EMaintenanceStatus.Assigned });
        if (freshChat)
            db.MaintenanceRequests.Add(new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = target.Id,
                Title = "Front door keypad code 2739", Status = EMaintenanceStatus.Assigned });
        await db.SaveChangesAsync();

        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        properties.Setup(x => x.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(
        [
            new LoadPropertyDto { Id = target.Id, OrganizationId = OrganizationId, Name = target.Name, Units = [new() { RentAmount = 2100 }] },
            new LoadPropertyDto { Id = other.Id, OrganizationId = OrganizationId, Name = other.Name, Units = [new() { RentAmount = 2845 }] }
        ]);
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(x => x.GetLeasesByOrganizationId(OrganizationId, false)).ReturnsAsync(
        [
            new LoadLeaseDto { Id = 301, PropertyId = target.Id, IsActive = true, RentAmount = hasScheduledRent ? 2100m : null },
            new LoadLeaseDto { Id = 302, PropertyId = other.Id, IsActive = true, RentAmount = 2650 }
        ]);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        payments.Setup(x => x.GetLifetimeRentPaymentsByOrganizationId(OrganizationId)).ReturnsAsync(
            hasRecordedPayment
                ? [new LoadPaymentDto { LeaseId = 301, PropertyId = target.Id, Amount = 1125, Status = "Completed", PaymentDate = new DateTime(2026, 11, 5) },
                    new LoadPaymentDto { LeaseId = 302, PropertyId = other.Id, Amount = 2460, Status = "Completed", PaymentDate = new DateTime(2026, 11, 12) }]
                : [new LoadPaymentDto { LeaseId = 302, PropertyId = other.Id, Amount = 2460, Status = "Completed", PaymentDate = new DateTime(2026, 11, 12) }]);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, properties.Object, model.Object, leases.Object, payments.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto
            {
                ClientRequestId = "property-status", ConversationId = freshChat ? null : conversation.Id, Message = message, VoiceMode = voiceMode,
                ContextPropertyId = contextPropertyId
            });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().ContainAll("Occupancy: 1 of 1 unit occupied", freshChat ? "Open repairs: 2" : "Open repairs: 1", "Open sink repair");
        result.Data.Sources.Select(source => source.Kind).Should().BeEquivalentTo(["portfolio", "rent-payments", "maintenance"]);
        result.Data.VoiceReply.Should().Be(voiceMode ? result.Data.Content : null);
        if (hasScheduledRent)
        {
            result.Data.Content.Should().Contain("Scheduled monthly rent: $2,100.00");
            result.Data.Metrics.Should().Contain(metric => metric.Label == "Scheduled monthly rent" && metric.Value == "2100.00" && metric.Money);
        }
        else
        {
            result.Data.Content.Should().Contain("Scheduled monthly rent: unavailable");
            result.Data.Metrics.Should().NotContain(metric => metric.Label == "Scheduled monthly rent");
        }
        if (hasRecordedPayment)
        {
            result.Data.Content.Should().Contain("Recorded payments: $1,125.00 for November 5, 2026");
            result.Data.Metrics.Should().Contain(metric => metric.Label == "Recorded payments" && metric.Value == "1125.00" && metric.Money);
        }
        else
        {
            result.Data.Content.Should().Contain("Recorded payments: no recorded payments are available");
            result.Data.Items.Should().Contain(item => item.Title == "Recorded payments" && item.Detail.Contains("No recorded payments"));
        }
        result.Data.Content.Should().NotContainAny("Other property repair", "Completed roof work", "$2,650.00", "$2,460.00", "$0.00", "2739");
        (await db.WrenConversations.SingleAsync()).PropertyId.Should().BeNull();
        properties.Verify(x => x.GetPropertiesByOrganizationId(OrganizationId), Times.Once);
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Give me a status update on Cross Org Secret", "couldn't match")]
    [InlineData("Give me a status update on Shannon House", "more than one property")]
    [InlineData("What’s the status on my missing property?", "couldn't match")]
    [InlineData("What’s the status on my Shannon House property?", "more than one property")]
    public async Task Chat_AmbiguousOrOutsideWorkspaceStatus_DoesNotReadPropertyDetails(string message, string expected)
    {
        await using var db = Db();
        SeedAuthority(db);
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        properties.Setup(x => x.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(
        [
            new LoadPropertyDto { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House Property" },
            new LoadPropertyDto { Id = 102, OrganizationId = OrganizationId, Name = "Shannon House" },
            new LoadPropertyDto { Id = 103, OrganizationId = 999, Name = "Cross Org Secret Property" }
        ]);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "unmatched-property-status", Message = message });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Contain(expected);
        result.Data.Sources.Should().BeEmpty();
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Update the status of Shannon House property.")]
    [InlineData("Give me a status update on Shannon House and change the rent payment.")]
    public async Task Chat_ActualUpdateRequests_StillGoThroughTheWriteGuard(string message)
    {
        await using var db = Db();
        SeedAuthority(db);
        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "blocked-property-update", Message = message });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Contain("tool is not available yet");
        result.Data.Sources.Should().BeEmpty();
        properties.VerifyNoOtherCalls();
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, "Summarize urgent maintenance with request details.")]
    [InlineData(false, "Summarize urgent maintenance with request details.")]
    public async Task Chat_UrgentMaintenance_ProvidesAuthorizedDetailsAndRechecksAccessOnRead(bool propertyScoped, string question)
    {
        await using var db = Db();
        SeedAuthority(db);
        var member = await db.OrganizationMembers.SingleAsync();
        member.CanManageMaintenance = true;
        const string propertyName = "101 Maple Street";
        var property = new Property { OrganizationId = OrganizationId, Name = propertyName, StreetAddress = "150 Private Road" };
        var otherProperty = new Property { OrganizationId = OrganizationId, Name = "Other Property" };
        db.Properties.AddRange(property, otherProperty);
        await db.SaveChangesAsync();
        var actionDeadline = new DateTimeOffset(2026, 11, 28, 18, 0, 0, TimeSpan.Zero);
        var request = new MaintenanceRequest
        {
            OrganizationId = OrganizationId,
            PropertyId = property.Id,
            UnitName = "Garden flat",
            Title = "Kitchen sink leaking",
            Description = "Water pools under the cabinet. Gate code: 4729. Email resident@example.test. https://files.example.test/private",
            LandlordSummary = "Supply line appears loose",
            LocationDetails = "Kitchen cabinet",
            Status = EMaintenanceStatus.Assigned,
            Priority = EMaintenancePriority.High,
            Urgency = MaintenanceUrgency.Emergency,
            AssignedToType = EAssignedToType.OneTimeContact,
            AssignedContactName = "River Repairs",
            AssignedContactEmail = "vendor@example.test",
            ActionByUtc = actionDeadline,
            CreatedAt = actionDeadline.UtcDateTime,
            PreferredWindows = [new() { StartsAtUtc = actionDeadline, EndsAtUtc = actionDeadline.AddHours(2), AccessInstructions = "Use hidden spare key 8263" }],
            Estimates = [new() { Status = MaintenanceEstimateStatus.Submitted, Amount = 125, Scope = "Replace supply line" }],
            Attachments = [new() { LifecycleState = MaintenanceAttachmentLifecycleState.Active, MediaType = MaintenanceAttachmentMediaType.Photo,
                Purpose = MaintenanceAttachmentPurpose.Intake, FileName = "private-photo.jpg", BlobName = "private-blob-path" }]
        };
        db.MaintenanceRequests.AddRange(request,
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = otherProperty.Id, Priority = EMaintenancePriority.High,
                CreatedAt = actionDeadline.UtcDateTime, Title = "Outside selected property" },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = property.Id, Priority = EMaintenancePriority.High,
                Status = EMaintenanceStatus.Resolved, CreatedAt = actionDeadline.UtcDateTime, Title = "Previously resolved leak" },
            new MaintenanceRequest { OrganizationId = 999, PropertyId = (await db.Properties.SingleAsync(item => item.OrganizationId == 999)).Id,
                Priority = EMaintenancePriority.High, CreatedAt = actionDeadline.UtcDateTime, Title = "Other organization report" });
        var timeline = new Conversation { OrganizationId = OrganizationId, Participants = [new() { UserId = UserId }] };
        db.Conversations.Add(timeline);
        await db.SaveChangesAsync();
        db.ConversationTimelineEntries.AddRange(
            new ConversationTimelineEntry { OrganizationId = OrganizationId, ConversationId = timeline.Id, ContextKind = "maintenance",
                ContextId = request.Id, Sequence = 1, Kind = TimelineEntryKind.Maintenance, Summary = "Plumber dispatched" },
            new ConversationTimelineEntry { OrganizationId = OrganizationId, ConversationId = timeline.Id, ContextKind = "maintenance",
                ContextId = request.Id, Sequence = 2, Kind = TimelineEntryKind.Maintenance, Visibility = TimelineVisibility.StaffOnly,
                Summary = "Hidden staff conversation" });
        await db.SaveChangesAsync();

        string? prompt = null;
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .Callback<string, int>((value, _) => prompt = value)
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "Kitchen sink leaking at WREN_MAINT_LABEL_1. Water pools under the cabinet.",
                Items = [new() { Title = "WREN_MAINT_LABEL_1", Detail = "Kitchen sink leaking" }]
            }));
        var service = Service(db, Mock.Of<IPropertyRepository>(), model.Object);
        var chat = new WrenChatRequestDto { ClientRequestId = "urgent-maintenance-details", Message = question,
            PropertyId = propertyScoped ? property.Id : null };

        var result = await service.ChatAsync(OrganizationId, UserId, chat);

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().Contain(propertyName).And.Contain("Water pools under the cabinet");
        result.Data.Items.Should().ContainSingle().Which.Title.Should().Be(propertyName);
        result.Data.Sources.Should().ContainSingle(source => source.Kind == "maintenance");
        prompt.Should().ContainAll("Kitchen sink leaking", "WREN_MAINT_LABEL_1", "Water pools under the cabinet", "Supply line appears loose",
            "Kitchen cabinet", "Plumber dispatched", "Replace supply line", "Assigned", "ActionByUtc", "PreferredWindows", "Photo");
        prompt.Should().NotContainAny(propertyName, "150 Private Road", "Garden flat", "River Repairs", "4729", "8263", "resident@example.test",
            "vendor@example.test", "files.example.test", "private-photo.jpg", "private-blob-path", "Hidden staff conversation",
            "Other organization report", "Previously resolved leak");
        if (propertyScoped)
            prompt.Should().NotContain("Outside selected property");
        else
            prompt.Should().Contain("Outside selected property");
        var reopened = await service.GetConversationAsync(OrganizationId, UserId, result.Data.ConversationId);
        reopened.Data!.Messages.Single(message => message.Role == "assistant").Content.Should().Be(result.Data.Content);

        member.CanManageMaintenance = false;
        await db.SaveChangesAsync();

        var restricted = await service.GetConversationAsync(OrganizationId, UserId, result.Data.ConversationId);
        var restrictedMessage = restricted.Data!.Messages.Single(message => message.Role == "assistant");
        restrictedMessage.Content.Should().NotContain(propertyName).And.NotContain("Kitchen sink");
        restrictedMessage.Items.Should().BeEmpty();
        var replay = await service.ChatAsync(OrganizationId, UserId, chat);
        replay.StatusCode.Should().Be(403);
        model.Verify(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800), Times.Once);
    }

    [Theory]
    [InlineData("Which property was it from?", true)]
    [InlineData("What property is maintenance request MR-2026-0032 for?", false)]
    public async Task Chat_MaintenancePropertyQuestion_ReadsTheAuthorizedRequestAndSpeaksTheProperty(string question, bool usePage)
    {
        await using var db = Db();
        SeedAuthority(db);
        var property = new Property { OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" };
        db.Properties.Add(property);
        await db.SaveChangesAsync();
        var selected = new MaintenanceRequest
        {
            OrganizationId = usePage ? null : OrganizationId, PropertyId = property.Id, OrderNumber = "MR-2026-0032",
            Status = EMaintenanceStatus.Resolved, Title = "Repaired kitchen sink", UpdatedAt = DateTime.UtcNow.AddMonths(-2)
        };
        db.MaintenanceRequests.Add(selected);
        db.MaintenanceRequests.AddRange(Enumerable.Range(0, 30).Select(index => new MaintenanceRequest
        {
            OrganizationId = OrganizationId, PropertyId = property.Id, Title = $"New repair {index}", UpdatedAt = DateTime.UtcNow
        }));
        await db.SaveChangesAsync();
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict));
        var request = new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-property-answer", Message = question, VoiceMode = true,
            ContextMaintenanceRequestId = usePage ? selected.Id : null
        };

        var response = await service.ChatAsync(OrganizationId, UserId, request);

        response.Success.Should().BeTrue(response.Message);
        response.Data!.Content.Should().Be("That maintenance request is for Shannon House.");
        response.Data.VoiceReply.Should().Contain("Shannon House");
        response.Data.Sources.Should().ContainSingle(source => source.Kind == "maintenance");
        var replay = await service.ChatAsync(OrganizationId, UserId, request);
        replay.Data!.VoiceReply.Should().Contain("Shannon House");
        request.ContextMaintenanceRequestId = selected.Id + 1;
        var differentPage = await service.ChatAsync(OrganizationId, UserId, request);
        differentPage.StatusCode.Should().Be(409);

        var followUp = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-property-follow-up", ConversationId = response.Data.ConversationId,
            Message = "What property is it for?", VoiceMode = true
        });
        followUp.Data!.Content.Should().Be(response.Data.Content);
    }

    [Theory]
    [InlineData("Anything still broke over there?", true, false, false)]
    [InlineData("What’s still up in the air at Edgemont?", false, false, false)]
    [InlineData("Any tickets nobody’s picked up yet?", true, true, false)]
    [InlineData("Any open tickets for my properties?", false, false, true)]
    public async Task Chat_CasualOpenMaintenanceQuestions_UseThePropertyScopeAndExcludeClosedTickets(string question, bool usePropertyContext,
        bool unassignedOnly, bool portfolio)
    {
        await using var db = Db();
        SeedAuthority(db);
        var member = await db.OrganizationMembers.SingleAsync();
        member.CanManageMaintenance = true;
        var edgemont = new Property { OrganizationId = OrganizationId, LandlordId = UserId, Name = "Edgemont" };
        var other = new Property { OrganizationId = OrganizationId, LandlordId = UserId, Name = "Other property" };
        db.Properties.AddRange(edgemont, other);
        await db.SaveChangesAsync();
        db.MaintenanceRequests.AddRange(
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = edgemont.Id, Title = "Open kitchen leak", Status = EMaintenanceStatus.Reported },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = edgemont.Id, Title = "Assigned faucet repair",
                Status = EMaintenanceStatus.Assigned, AssignedToType = EAssignedToType.Vendor },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = edgemont.Id, Title = "Closed roof repair", Status = EMaintenanceStatus.Resolved },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = other.Id, Title = "Side gate hinge", Status = EMaintenanceStatus.Reported });
        await db.SaveChangesAsync();
        string? prompt = null;
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(service => service.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .Callback<string, int>((value, _) => prompt = value)
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new() { Content = "There is one open repair." }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        long? conversationId = null;
        if (question.StartsWith("Anything", StringComparison.Ordinal))
        {
            var previous = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
            {
                ClientRequestId = "seed-maintenance-property-focus", Message = "What’s still up in the air at Edgemont?"
            });
            previous.Success.Should().BeTrue(previous.Message);
            conversationId = previous.Data!.ConversationId;
        }
        var result = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = $"casual-maintenance-{Guid.NewGuid():N}", Message = question,
            ConversationId = conversationId, ContextPropertyId = usePropertyContext && conversationId == null ? edgemont.Id : null
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Sources.Should().ContainSingle(source => source.Kind == "maintenance");
        prompt.Should().Contain("Open kitchen leak").And.NotContain("Closed roof repair");
        if (unassignedOnly) prompt.Should().NotContain("Assigned faucet repair");
        else prompt.Should().Contain("Assigned faucet repair");
        if (portfolio) prompt.Should().Contain("Side gate hinge");
        else prompt.Should().NotContain("Side gate hinge");
    }

    [Theory]
    [InlineData("Delete the rent payment for lease #42", "Tell me the payment number")]
    [InlineData("Delete payment #42 and payment #43", "Please provide one payment number")]
    [InlineData("Update payment #42 to $10.123", "valid dollar amount")]
    public async Task Chat_PaymentMutation_DoesNotDraftAnAmbiguousTargetOrAmount(string question, string expected)
    {
        await using var db = Db();
        SeedAuthority(db);
        var member = await db.OrganizationMembers.SingleAsync();
        member.Role = "Manager";
        member.CanManageBilling = true;
        await db.SaveChangesAsync();
        var payments = new Mock<IPaymentService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict),
            paymentService: payments.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "ambiguous-payment-mutation", Message = question
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().Contain(expected);
        result.Data.PendingConfirmation.Should().BeNull();
        (await db.WrenActionConfirmations.AnyAsync()).Should().BeFalse();
        payments.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Let's take a look at Shannon House property.", null, false)]
    [InlineData("Could we review the property named Shannon House?", null, false)]
    [InlineData("Show me Shannon House", null, false)]
    [InlineData("Let’s review this property", 101L, false)]
    [InlineData("lets review this property", 101L, false)]
    [InlineData("Take me to the page for Shannon House", null, true)]
    public async Task Chat_PropertyView_ResolvesNaturalRequestsWithoutSendingNamesToTheModel(string question,
        long? contextPropertyId, bool explicitNavigation)
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" },
            new Property { Id = 102, OrganizationId = 999, Name = "Shannon House" });
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "property-natural-view", Message = question, ContextPropertyId = contextPropertyId
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().NotBeNull();
        result.Data.Navigation!.Route.Should().Be("/landlord/property/101");
        result.Data.Navigation.Explicit.Should().Be(explicitNavigation);
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_ModelPropertyView_AsksForAddressWhenTheNameMatchesTwoProperties()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House Property", StreetAddress = "10 Main Street" },
            new Property { Id = 102, OrganizationId = OrganizationId, Name = "Shannon House Property", StreetAddress = "20 Main Street" });
        await db.SaveChangesAsync();
        var model = NamedPropertyPlanner();
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "property-model-ambiguous", Message = "No, I want to look at the Shannon House property."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().BeNull();
        result.Data.Content.Should().Contain("street address");
        model.VerifyAll();
    }

    [Theory]
    [InlineData("Hey, uh, let's, let's take a look at Shannon House property.")]
    [InlineData("No, I want to look at the Shannon House property.")]
    [InlineData("I was hoping you could bring up Shannon House for me.")]
    public async Task Chat_ModelPropertyView_OpensAnAuthorizedPropertyUsingRedactedSpeech(string question)
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House Property", StreetAddress = "10 Main Street" },
            new Property { Id = 102, OrganizationId = 999, Name = "Shannon House Property" });
        await db.SaveChangesAsync();
        var model = NamedPropertyPlanner();
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "property-model-natural", Message = question, VoiceMode = true
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().BeEquivalentTo(new WrenNavigationDto { Route = "/landlord/property/101", Explicit = true });
        result.Data.Content.Should().Contain("Shannon House Property");
        result.Data.VoiceReply.Should().Contain("Shannon House Property");
        model.Verify(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.Is<string>(prompt =>
            prompt.Contains("WREN_PROPERTY_REF") && !prompt.Contains("Shannon House") && !prompt.Contains("Main Street")), 300), Times.Once);
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Chat_ModelPropertyView_CannotOpenAPropertyOutsideTheOrganizationOrChatScope(bool sameOrganization)
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 101, OrganizationId = sameOrganization ? OrganizationId : 999, Name = "Shannon House Property" },
            new Property { Id = 102, OrganizationId = OrganizationId, Name = "Selected Property" });
        await db.SaveChangesAsync();
        var model = NamedPropertyPlanner();
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new() { Content = "Which property do you mean?" }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "property-model-outside", Message = "No, I want to look at the Shannon House property.",
            PropertyId = sameOrganization ? 102L : null
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().BeNull();
        result.Data.Content.Should().NotContain("Shannon House");
        model.VerifyAll();
    }

    private static Mock<IOpenAIService> NamedPropertyPlanner()
    {
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                OpenPage = new() { Destination = "named-property" }, AnswerWithoutOrganizationData = true
            }));
        return model;
    }

    [Fact]
    public async Task Chat_PropertyFollowUp_UsesTheLastViewedPropertyEvenWithoutThePageHint()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House Property" },
            new Property { Id = 102, OrganizationId = OrganizationId, Name = "Victoria Avenue" });
        await db.SaveChangesAsync();
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(x => x.GetLeasesByOrganizationId(OrganizationId, false)).ReturnsAsync(
            [new() { Id = 201, PropertyId = 101 }, new() { Id = 202, PropertyId = 102 }]);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        payments.Setup(x => x.GetLifetimeRentPaymentsByOrganizationId(OrganizationId)).ReturnsAsync(
            [
                new() { Id = 301, LeaseId = 201, PropertyId = 101, PaymentDate = new DateTime(2026, 11, 20), Status = "Completed", Amount = 1200m },
                new() { Id = 302, LeaseId = 202, PropertyId = 102, PaymentDate = new DateTime(2026, 11, 27), Status = "Completed", Amount = 1500m }
            ]);
        var answerPrompts = new List<string>();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new() { Scopes = ["rent-payments"] }));
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.Is<string>(prompt =>
            prompt.Contains("Question: \"When was the last payment for Willow Place property?\"")), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new() { Scopes = ["rent-payments"], NeedsPropertyMatch = true }));
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .Callback<string, int>((prompt, _) => answerPrompts.Add(prompt))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new() { Content = "Here's the latest payment." }));
        var rentCollection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        rentCollection.Setup(x => x.GetRentCollection(OrganizationId, 101, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new() { Summary = new() }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object, leases.Object, payments.Object, rentCollection.Object);

        var opened = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "focus-open-shannon", Message = "Let's take a look at Shannon House property." });
        opened.Data!.Navigation!.Route.Should().Be("/landlord/property/101");
        var assistant = await db.WrenMessages.SingleAsync(message => message.Id == opened.Data.AssistantMessageId);
        var legacyReceipt = System.Text.Json.Nodes.JsonNode.Parse(assistant.ResponseJson!)!.AsObject();
        legacyReceipt.Remove("_propertyFocus");
        assistant.ResponseJson = legacyReceipt.ToJsonString();
        await db.SaveChangesAsync();

        var directRent = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-rent-collection", ConversationId = opened.Data.ConversationId,
            Message = "Show rent collection"
        });
        directRent.Data!.Navigation!.Route.Should().Be("/landlord/leases?view=overdue&propertyId=101");
        rentCollection.VerifyAll();

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-payment-shannon", ConversationId = opened.Data.ConversationId,
            Message = "Hmm, when was the? When was the last payment?", VoiceMode = true
        });
        result.Success.Should().BeTrue(result.Message);
        answerPrompts.Single().Should().ContainAll("Selected property only", "2026-11-20", "1200").And
            .NotContainAny("2026-11-27", "1500", "Shannon House Property");

        var named = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-payment-victoria", ConversationId = opened.Data.ConversationId,
            Message = "When was the last payment for Victoria Avenue?", ContextPropertyId = 101
        });
        named.Success.Should().BeTrue(named.Message);
        answerPrompts[1].Should().ContainAll("Selected property only", "2026-11-27", "1500").And.NotContainAny("2026-11-20", "1200");

        var continued = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-victoria-continued", ConversationId = opened.Data.ConversationId,
            Message = "And how much was it?"
        });
        continued.Success.Should().BeTrue(continued.Message);
        answerPrompts[2].Should().Contain("2026-11-27").And.NotContain("2026-11-20");

        var unknown = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-payment-unknown", ConversationId = opened.Data.ConversationId,
            Message = "When was the last payment for Willow Place property?"
        });
        unknown.Success.Should().BeTrue(unknown.Message);
        unknown.Data!.Sources.Should().BeEmpty();
        unknown.Data.Content.Should().Contain("Which property should I check?");
        answerPrompts.Should().HaveCount(3);

        var portfolio = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-payments-all", ConversationId = opened.Data.ConversationId,
            Message = "Now check the latest rent payment across all my properties.", ContextPropertyId = 101
        });
        portfolio.Success.Should().BeTrue(portfolio.Message);
        answerPrompts[3].Should().ContainAll("2026-11-20", "2026-11-27").And.NotContain("Selected property only");

        var portfolioFollowUp = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-payments-all-continue", ConversationId = opened.Data.ConversationId,
            Message = "When was that payment?", ContextPropertyId = 101
        });
        portfolioFollowUp.Success.Should().BeTrue(portfolioFollowUp.Message);
        answerPrompts[4].Should().ContainAll("2026-11-20", "2026-11-27").And.NotContain("Selected property only");
        (await db.WrenConversations.SingleAsync()).PropertyId.Should().BeNull();
    }

    [Fact]
    public async Task Chat_PropertyFollowUp_AsksForANewPropertyWhenTheLastViewedPropertyWasDeleted()
    {
        await using var db = Db();
        SeedAuthority(db);
        var property = new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" };
        db.Properties.Add(property);
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new() { Scopes = ["rent-payments"] }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object,
            Mock.Of<ILeaseRepository>(MockBehavior.Strict), Mock.Of<IPaymentRepository>(MockBehavior.Strict));
        var opened = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "focus-open-then-delete", Message = "Open Shannon House" });
        opened.Data!.Navigation!.Route.Should().Be("/landlord/property/101");
        property.IsDeleted = true;
        await db.SaveChangesAsync();

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-stale-payment", ConversationId = opened.Data.ConversationId,
            Message = "When was the last payment?"
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().Contain("no longer available");
        result.Data.Sources.Should().BeEmpty();
        model.VerifyAll();
    }

    [Fact]
    public async Task Chat_PropertyFollowUp_ChecksOverdueRentForThePropertyInView()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" });
        await db.SaveChangesAsync();
        var rentCollection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        rentCollection.Setup(x => x.GetRentCollection(OrganizationId, 101, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new() { RentRecords = [] }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict),
            rentCollection: rentCollection.Object);
        var opened = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "focus-overdue-open", Message = "Open Shannon House" });
        opened.Data!.Navigation!.Route.Should().Be("/landlord/property/101");

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-overdue-followup", ConversationId = opened.Data.ConversationId,
            Message = "Is there any overdue rent for that property?"
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().Be("Shannon House has no overdue rent right now.");
        result.Data.Sources.Should().ContainSingle(source => source.Kind == "rent-collection");
        rentCollection.VerifyAll();
    }

    [Fact]
    public async Task Chat_PropertyFollowUp_LatestPaymentReturnsOneCompletedLedgerRecord()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" });
        await db.SaveChangesAsync();
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(x => x.GetLeasesByOrganizationId(OrganizationId, false)).ReturnsAsync(
            [new() { Id = 201, PropertyId = 101 }, new() { Id = 202, PropertyId = 102 }]);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        payments.Setup(x => x.GetLifetimeRentPaymentsByOrganizationId(OrganizationId)).ReturnsAsync(
            [
                new() { Id = 301, LeaseId = 201, PaymentDate = new DateTime(2026, 11, 7), Status = "Completed", Amount = 500m },
                new() { Id = 302, LeaseId = 201, PaymentDate = new DateTime(2026, 11, 8), Status = "Completed", Amount = 690m },
                new() { Id = 303, LeaseId = 202, PaymentDate = new DateTime(2026, 11, 27), Status = "Completed", Amount = 1500m },
                new() { Id = 304, LeaseId = 201, PaymentDate = new DateTime(2026, 11, 28), Status = "Disputed", CompletedAt = new DateTime(2026, 11, 28), Amount = 1200m }
            ]);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var plan = JsonSerializer.Deserialize<AICopilotService.WrenReadPlan>("""
            { "LatestRentPayment": true, "Scopes": ["rent-payments"] }
            """)!;
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(plan));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object, leases.Object, payments.Object);
        var opened = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "focus-latest-open", Message = "Open Shannon House" });

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "focus-latest-payment", ConversationId = opened.Data!.ConversationId,
            Message = "Hmm, when was the? When was the last payment?", VoiceMode = true
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().ContainAll("November 8, 2026", "$690.00").And.NotContain("$1,190");
        result.Data.VoiceReply.Should().ContainAll("November 8, 2026", "$690.00");
        result.Data.Sources.Should().ContainSingle(source => source.Kind == "rent-payments");
        model.VerifyAll();
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_PropertyView_AsksForAnAddressWhenNamesAreAmbiguous()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { OrganizationId = OrganizationId, Name = "Shannon House", StreetAddress = "10 Main Street" },
            new Property { OrganizationId = OrganizationId, Name = "Shannon House", StreetAddress = "20 Main Street" });
        await db.SaveChangesAsync();
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict));

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "property-ambiguous-view", Message = "Let's look at Shannon House."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().BeNull();
        result.Data.Content.Should().Contain("more than one");
    }

    [Fact]
    public async Task Chat_NamedPropertyView_ReturnsGroundedLeaseTenantAndRentDetails()
    {
        await using var db = Db();
        SeedAuthority(db);
        var property = new Property
        {
            Id = 411, OrganizationId = OrganizationId, LandlordId = UserId,
            Name = "Shannon House Property", StreetAddress = "10 Fixture Avenue SW, Unit 2"
        };
        var unit = new Unit { Id = 412, PropertyId = property.Id, OrganizationId = OrganizationId, Name = "Unit 1" };
        var lease = new Lease
        {
            Id = 413, OrganizationId = OrganizationId, UnitId = unit.Id, IsActive = true,
            RentAmount = 1200m, RentFrequency = "monthly", StartDate = DateTime.UtcNow.Date.AddMonths(-2),
            EndDate = DateTime.UtcNow.Date.AddMonths(10)
        };
        var tenant = new Tenant { Id = 414, OrganizationId = OrganizationId, UnitId = unit.Id, Firstname = "Jason", Lastname = "Bourne" };
        db.AddRange(property, unit, lease, tenant, new TenantLease { LeaseId = lease.Id, TenantId = tenant.Id });
        await db.SaveChangesAsync();
        var collection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        collection.Setup(source => source.GetRentCollection(OrganizationId, property.Id, null, true, null))
            .ReturnsAsync(ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new()
            {
                RentRecords = [new() { LeaseId = lease.Id, PropertyId = property.Id, RentDue = 2400m, OverdueAmount = 1200m }]
            }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict),
            rentCollection: collection.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "named-property-grounded-details", Message = "Tell me about Shannon House."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().ContainAll("Shannon House Property", "1 active lease", "$2,400 rent due", "Jason Bourne");
        result.Data.Navigation!.Route.Should().Be($"/landlord/property/{property.Id}");
        result.Data.Navigation.Explicit.Should().BeFalse();
        result.Data.Items.Should().Contain(item => item.Title == "Address" && item.Detail == "10 Fixture Avenue SW, Unit 2");
        result.Data.Items.Should().Contain(item => item.Title == $"Lease #{lease.Id} · Unit 1" &&
            item.Detail.Contains("Jason Bourne") && item.Value == "$1,200 /mo");
        var history = await service.GetConversationAsync(OrganizationId, UserId, result.Data.ConversationId);
        history.Data!.Messages.Single(item => item.Role == "assistant").Items.Should().Contain(item =>
            item.Title == "Address" && item.Detail == "10 Fixture Avenue SW, Unit 2");
    }

    [Fact]
    public async Task Chat_NamedPropertyRead_ClarifiesWhenThePropertyDoesNotExist()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict));

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "named-property-not-found", Message = "Tell me about 999 Nowhere Lane."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().Contain("couldn’t match that property");
        result.Data.Navigation.Should().BeNull();
    }

    [Theory]
    [InlineData("Show me lease #42", "/landlord/leases/42", false)]
    [InlineData("Open the page for lease #42", "/landlord/leases/42", true)]
    [InlineData("What can you tell me about lease #42?", null, false)]
    public async Task Chat_FocusedLease_ReadsAuthorizedDetailsAndOnlyRoutesViewRequests(string question, string? route, bool explicitNavigation)
    {
        await using var db = Db();
        SeedAuthority(db);
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(repo => repo.GetLeaseById(42, OrganizationId, It.IsAny<CancellationToken>())).ReturnsAsync(new LoadLeaseDto
        {
            Id = 42, IsActive = true, PropertyName = "Shannon House", UnitName = "Upper apartment", RentAmount = 1250m
        });
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict), leases.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "lease-details-navigation", Message = question
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Items.Should().Contain(item => item.Title == "Property" && item.Detail == "Shannon House");
        result.Data.Navigation?.Route.Should().Be(route);
        if (route != null) result.Data.Navigation!.Explicit.Should().Be(explicitNavigation);
        leases.VerifyAll();
    }

    [Fact]
    public async Task Chat_FocusedLease_IncludesRecordedDepositAndTenantDetails()
    {
        await using var db = Db();
        SeedAuthority(db);
        var property = new Property { Id = 421, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" };
        var unit = new Unit { Id = 422, PropertyId = property.Id, OrganizationId = OrganizationId, Name = "Unit 1" };
        var persistedLease = new Lease { Id = 423, OrganizationId = OrganizationId, UnitId = unit.Id, IsActive = true };
        var receipt = new Deposit { LeaseId = persistedLease.Id, OrganizationId = OrganizationId, Amount = 110m, ReceivedDate = DateTime.UtcNow.Date };
        db.AddRange(property, unit, persistedLease, receipt,
            new Payment { LeaseId = persistedLease.Id, PropertyId = property.Id, OrganizationId = OrganizationId,
                Deposit = receipt, Amount = 110m, Status = "Completed", PaymentDate = DateTime.UtcNow.Date });
        await db.SaveChangesAsync();
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(repository => repository.GetLeaseById(423, OrganizationId, It.IsAny<CancellationToken>())).ReturnsAsync(new LoadLeaseDto
        {
            Id = 423, IsActive = true, PropertyId = property.Id, PropertyName = "Shannon House", UnitName = "Unit 1", RentAmount = 1000m,
            EndDate = new DateTime(2027, 11, 30),
            Tenants = [new() { Firstname = "Jason", Lastname = "Bourne" }]
        });
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict),
            leases.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "lease-deposit-details", Message = "What is the rent and deposit for lease 423?"
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().ContainAll("lease #423", "$1,000", "$110");
        result.Data!.Items.Should().Contain(item => item.Title == "Tenants" && item.Detail == "Jason Bourne");
        result.Data.Items.Should().Contain(item => item.Title == "Deposit-type payments" && item.Value == "$110.00");
        var term = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "lease-direct-end-date", Message = "When does lease 423 end?",
            ConversationId = result.Data.ConversationId
        });
        term.Data!.Content.Should().Be("Lease #423 ends on November 30, 2027.");
        term.Data.Navigation.Should().BeNull();
        leases.VerifyAll();
    }

    [Fact]
    public async Task Chat_CollectionHistoryRequest_UsesScopedHistoryReaderAndReturnsTheCollectionView()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict));

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "collection-history-navigation", Message = "Show me rent collection history"
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().Contain("rent collection history");
        result.Data.Navigation!.Route.Should().Be("/landlord/leases?view=overdue");
        result.Data.Navigation.Explicit.Should().BeFalse();
    }

    [Theory]
    [InlineData("Open the overdue leases page", "leases", "overdue", "/landlord/leases?view=overdue")]
    [InlineData("Open the overdue leases page", " Leases ", " Overdue ", "/landlord/leases?view=overdue")]
    [InlineData("Show me where rent is past due", "leases", "overdue", "/landlord/leases?view=overdue")]
    [InlineData("I'd like to go to the screen for upcoming lease renewals", "leases", "renewals", "/landlord/leases?view=renewals")]
    [InlineData("Where can I find my rental applicants?", "listings", "applications", "/landlord/listings?tab=applications")]
    [InlineData("Could you bring up my expense tracker?", "finances", "expenses", "/landlord/finances?tab=expenses")]
    [InlineData("Where do I go to see my maintenance requests?", "maintenance", null, "/landlord/maintenances")]
    public async Task Chat_ModelPageIntent_OpensSupportedViewAndReplaysWithoutCallingModelAgain(
        string question, string destination, string? filter, string expectedRoute)
    {
        await using var db = Db();
        SeedAuthority(db);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var plan = JsonSerializer.Deserialize<AICopilotService.WrenReadPlan>(JsonSerializer.Serialize(new
        {
            AnswerWithoutOrganizationData = true,
            OpenPage = new { Destination = destination, Filter = filter, Route = "/landlord/leases/999" }
        }))!;
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(plan));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);
        var request = new WrenChatRequestDto { ClientRequestId = "model-page-navigation", Message = question };

        var result = await service.ChatAsync(OrganizationId, UserId, request);
        var replay = await service.ChatAsync(OrganizationId, UserId, request);

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().BeEquivalentTo(new WrenNavigationDto { Route = expectedRoute, Explicit = true });
        result.Data.Items.Should().BeEmpty();
        result.Data.PendingConfirmation.Should().BeNull();
        replay.Data!.Navigation.Should().BeEquivalentTo(result.Data.Navigation);
        model.Verify(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(
            It.Is<string>(prompt => prompt.Contains("\"openPage\"") && prompt.Contains("leases / overdue")), 300), Times.Once);
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_ModelPageIntent_CarriesOnlyTheVerifiedConversationPropertyIntoTheRoute()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" });
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var plan = JsonSerializer.Deserialize<AICopilotService.WrenReadPlan>("""
            { "OpenPage": { "Destination": "leases", "Filter": "overdue", "PropertyId": 999 } }
            """)!;
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(plan));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "scoped-page-navigation", PropertyId = 101, Message = "Open the overdue leases page"
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation!.Route.Should().Be("/landlord/leases?view=overdue&propertyId=101");
        model.VerifyAll();
    }

    [Theory]
    [InlineData("maintenance requests", "maintenance", null, "maintenances")]
    [InlineData("leases", "leases", null, "leases")]
    [InlineData("tenants", "tenants", null, "tenants")]
    [InlineData("payments", "finances", "payments", "payments")]
    [InlineData("checklists", "checklists", null, "checklists")]
    [InlineData("listings", "listings", null, "listings")]
    [InlineData("applications", "listings", "applications", "applications")]
    [InlineData("expenses", "finances", "expenses", "expenses")]
    [InlineData("documents", "documents", null, "documents")]
    [InlineData("settings", "settings", null, "settings")]
    public async Task Chat_ModelPageIntent_OpensTheVerifiedPropertyTab(string topic, string destination, string? filter, string tab)
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" });
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(
                It.Is<string>(prompt => prompt.Contains("[WREN_PROPERTY_REF]") && !prompt.Contains("Shannon House")), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                OpenPage = new() { Destination = destination, Filter = filter }
            }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "property-tab-navigation", Message = $"Open {topic} for Shannon House property."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().BeEquivalentTo(new WrenNavigationDto
        {
            Route = $"/landlord/property/101?tab={tab}", Explicit = true
        });
        model.VerifyAll();
    }

    [Fact]
    public async Task Chat_ModelPageIntent_OpensPortfolioMaintenanceWhenAskedForAllProperties()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" });
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new()
            {
                OpenPage = new() { Destination = "maintenance" }
            }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "portfolio-maintenance-navigation", ContextPropertyId = 101,
            Message = "Open maintenance requests for all properties."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().BeEquivalentTo(new WrenNavigationDto { Route = "/landlord/maintenances", Explicit = true });
        model.VerifyAll();
    }

    [Fact]
    public async Task Chat_WhenPageChangesInPinnedPropertyChat_AsksWhichPropertyBeforeActing()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" },
            new Property { Id = 102, OrganizationId = OrganizationId, Name = "Victoria Avenue" });
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, PropertyId = 101, Title = "Shannon House" };
        db.WrenConversations.Add(conversation);
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "property-context-conflict", ConversationId = conversation.Id, ContextPropertyId = 102,
            Message = "Rename this property to Green House", VoiceMode = true
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.PropertyContextChoice.Should().BeEquivalentTo(new WrenPropertyContextChoiceDto(101, "Shannon House", 102, "Victoria Avenue"));
        result.Data.VoiceReply.Should().ContainAll("Shannon House", "Victoria Avenue");
        result.Data.PendingConfirmation.Should().BeNull();
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Chat_ChoosingTheOpenProperty_KeepsTheConversationAndUsesTheNewProperty(bool pinned)
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House" },
            new Property { Id = 102, OrganizationId = OrganizationId, Name = "Victoria Avenue" });
        db.Units.AddRange(new Unit { Id = 201, PropertyId = 101, Name = "Main" }, new Unit { Id = 202, PropertyId = 102, Name = "Main" });
        db.Leases.AddRange(new Lease { Id = 501, OrganizationId = OrganizationId, UnitId = 201 },
            new Lease { Id = 502, OrganizationId = OrganizationId, UnitId = 202 });
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, PropertyId = pinned ? 101 : null, Title = "Lease review" };
        db.WrenConversations.Add(conversation);
        db.WrenMessages.Add(new WrenMessage
        {
            Conversation = conversation, Role = "assistant", Content = "Let's look at your lease.", ResponseJson = "{\"_propertyFocus\":101}"
        });
        var oldConfirmation = new WrenActionConfirmation
        {
            Conversation = conversation, OrganizationId = OrganizationId, UserId = UserId, ActionType = WrenActionTypes.CreateRentPayment,
            ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        };
        db.WrenActionConfirmations.Add(oldConfirmation);
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var offer = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "offer-context-switch", ConversationId = conversation.Id, ContextPropertyId = 102, Message = "View the lease."
        });
        offer.Data!.PropertyContextChoice.Should().NotBeNull();

        var stale = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "stale-context-choice", ConversationId = conversation.Id, ContextPropertyId = 102, Message = "View the lease.",
            ConfirmedContextPropertyId = 102, PropertyContextChoiceMessageId = offer.Data.AssistantMessageId + 1
        });
        stale.StatusCode.Should().Be(409);
        conversation.PropertyId.Should().Be(pinned ? 101 : null);

        var selected = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "select-open-property", ConversationId = conversation.Id, ContextPropertyId = 102, Message = "View the lease.",
            ConfirmedContextPropertyId = 102, PropertyContextChoiceMessageId = offer.Data.AssistantMessageId
        });
        selected.Success.Should().BeTrue(selected.Message);
        selected.Data!.ConversationId.Should().Be(conversation.Id);
        selected.Data.ConversationPropertyId.Should().Be(102);
        selected.Data.Navigation!.Route.Should().Be("/landlord/leases/502");
        oldConfirmation.Status.Should().Be("declined");

        var subsequent = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "continue-in-switched-chat", ConversationId = conversation.Id, Message = "View the lease."
        });
        subsequent.Data!.Navigation!.Route.Should().Be("/landlord/leases/502");
        var reopened = await service.GetConversationAsync(OrganizationId, UserId, conversation.Id);
        reopened.Data!.PropertyId.Should().Be(102);
        reopened.Data.Messages.Should().Contain(message => message.Content == "Let's look at your lease.");
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("/landlord/leases/999", null)]
    [InlineData("leases", "overdue&propertyId=999")]
    [InlineData("properties", "overdue")]
    public async Task Chat_InvalidOrAbsentModelPageIntent_AnswersWithoutNavigating(string? destination, string? filter)
    {
        await using var db = Db();
        SeedAuthority(db);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var plan = JsonSerializer.Deserialize<AICopilotService.WrenReadPlan>(JsonSerializer.Serialize(new
        {
            AnswerWithoutOrganizationData = true,
            OpenPage = destination == null ? null : new { Destination = destination, Filter = filter }
        }))!;
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(plan));
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "Which page do you mean?",
                Navigation = new() { Route = "/landlord/leases?view=overdue", Explicit = true }
            }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "invalid-model-page", Message = "Where do I go for that?"
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Content.Should().Be("Which page do you mean?");
        result.Data.Navigation.Should().BeNull();
        model.VerifyAll();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Chat_ModelPageIntent_ChecksVendorAccessBeforeReturningOrReplayingNavigation(bool startAsManager)
    {
        await using var db = Db();
        SeedAuthority(db);
        var member = await db.OrganizationMembers.SingleAsync();
        if (startAsManager)
        {
            member.Role = "Manager";
            await db.SaveChangesAsync();
        }
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var plan = JsonSerializer.Deserialize<AICopilotService.WrenReadPlan>("""
            { "OpenPage": { "Destination": "vendors" }, "AnswerWithoutOrganizationData": true }
            """)!;
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(plan));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);
        var request = new WrenChatRequestDto { ClientRequestId = "model-vendor-access", Message = "Where can I find our approved contractors?" };

        var result = await service.ChatAsync(OrganizationId, UserId, request);
        if (startAsManager)
        {
            result.Data!.Navigation!.Route.Should().Be("/landlord/vendors");
            member.Role = "Viewer";
            await db.SaveChangesAsync();
            result = await service.ChatAsync(OrganizationId, UserId, request);
        }

        result.Success.Should().BeFalse();
        result.StatusCode.Should().Be(403);
        result.Data.Should().BeNull();
        model.Verify(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300), Times.Once);
        model.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Show me calendar tasks", false)]
    [InlineData("Open my calendar", true)]
    public async Task Chat_WorkspaceCalendar_OnlyShowsSelectedProperty(string question, bool explicitNavigation)
    {
        await using var db = Db();
        SeedAuthority(db);
        var property = new Property { OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" };
        db.Properties.Add(property);
        await db.SaveChangesAsync();
        db.LandlordTasks.AddRange(
            new LandlordTask { OrganizationId = OrganizationId, PropertyId = property.Id, Title = "Inspect appliances", DueDate = DateTime.UtcNow.AddDays(1) },
            new LandlordTask { OrganizationId = OrganizationId, Title = "Other property work", DueDate = DateTime.UtcNow.AddDays(2) },
            new LandlordTask { OrganizationId = 999, PropertyId = property.Id, Title = "Private task", DueDate = DateTime.UtcNow.AddDays(3) });
        await db.SaveChangesAsync();
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict));

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "calendar-view-navigation", Message = question, PropertyId = property.Id
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Items.Should().ContainSingle().Which.Title.Should().Be("Inspect appliances");
        result.Data.Navigation!.Route.Should().Be("/landlord/calendar");
        result.Data.Navigation.Explicit.Should().Be(explicitNavigation);
    }

    [Theory]
    [InlineData("Show me maintenance request MR-2026-0310", true, false)]
    [InlineData("Take me to the page for maintenance request MR-2026-0310", true, true)]
    [InlineData("Open maintenance request MR-2026-0310", false, true)]
    [InlineData("What is the status of maintenance request MR-2026-0310?", true, false)]
    public async Task Chat_MaintenanceNavigation_UsesOnlyAuthorizedRecordsAndUserIntent(string question, bool sameWorkspace, bool explicitNavigation)
    {
        await using var db = Db();
        SeedAuthority(db);
        var property = new Property { OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" };
        db.Properties.Add(property);
        await db.SaveChangesAsync();
        var maintenance = new MaintenanceRequest
        {
            OrganizationId = sameWorkspace ? OrganizationId : 999,
            PropertyId = property.Id, OrderNumber = "MR-2026-0310", Title = "Leaking sink"
        };
        db.MaintenanceRequests.Add(maintenance);
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>();
        model.Setup(source => source.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "The request is reported.", Navigation = new() { Route = "/landlord/maintenance/999", Explicit = true }
            }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "maintenance-view-navigation", Message = question
        });

        result.Success.Should().BeTrue(result.Message);
        if (!sameWorkspace || question.StartsWith("What", StringComparison.Ordinal))
            result.Data!.Navigation.Should().BeNull();
        else
        {
            result.Data!.Navigation!.Route.Should().Be($"/landlord/maintenance/{maintenance.Id}");
            result.Data.Navigation.Explicit.Should().Be(explicitNavigation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Chat_MaintenancePropertyQuestion_DoesNotUseAnUnavailableRequestOrFallBackToAnother(bool byNumber)
    {
        await using var db = Db();
        SeedAuthority(db);
        var allowed = new Property { OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" };
        db.Properties.Add(allowed);
        await db.SaveChangesAsync();
        var current = new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = allowed.Id, Title = "This request" };
        var foreignProperty = await db.Properties.SingleAsync(property => property.OrganizationId == 999);
        var unavailable = new MaintenanceRequest
        {
            OrganizationId = 999, PropertyId = foreignProperty.Id, Title = "Private work", OrderNumber = "MR-2026-0043"
        };
        db.MaintenanceRequests.AddRange(current, unavailable);
        await db.SaveChangesAsync();
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict));

        var response = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-property-unavailable",
            Message = byNumber ? "Which property is maintenance request MR-2026-0043 for?" : "Which property was it from?",
            ContextMaintenanceRequestId = byNumber ? current.Id : unavailable.Id
        });

        response.Success.Should().BeTrue(response.Message);
        response.Data!.Content.Should().Contain("couldn’t find").And.NotContain("Shannon House").And.NotContain("Cross Org");
        response.Data.Sources.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Which property is bringing in the most rent?")]
    [InlineData("What can you tell me about my leases?")]
    public async Task Chat_MaintenancePageContext_DoesNotReplaceAnUnrelatedQuestion(string question)
    {
        await using var db = Db();
        SeedAuthority(db);
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(service => service.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new() { AnswerWithoutOrganizationData = true }));
        model.Setup(service => service.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new() { Content = "I can help with your question." }));
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var response = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "not-a-maintenance-question", Message = question, ContextMaintenanceRequestId = 17
        });

        response.Success.Should().BeTrue(response.Message);
        response.Data!.Content.Should().Be("I can help with your question.");
        response.Data.Sources.Should().BeEmpty();
        model.VerifyAll();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Chat_MaintenanceFollowUp_UsesTheOneRequestNamedInThePriorReply(bool draftStatusChange)
    {
        await using var db = Db();
        SeedAuthority(db);
        var member = await db.OrganizationMembers.SingleAsync();
        member.Role = "Manager";
        member.CanManageMaintenance = true;
        var selectedProperty = new Property { OrganizationId = OrganizationId, Name = "Shannon House" };
        var otherProperty = new Property { OrganizationId = OrganizationId, Name = "Other property" };
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Maintenance" };
        db.AddRange(selectedProperty, otherProperty, conversation);
        await db.SaveChangesAsync();
        var selected = new MaintenanceRequest
        {
            OrganizationId = OrganizationId, PropertyId = selectedProperty.Id, Title = "Loose front door knob",
            Status = EMaintenanceStatus.Assigned, RowVersion = [1]
        };
        var other = new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = otherProperty.Id, Title = "Leaking shower drain" };
        db.MaintenanceRequests.AddRange(selected, other);
        await db.SaveChangesAsync();
        db.WrenMessages.Add(new WrenMessage
        {
            Conversation = conversation, Role = "assistant", Content = "That request is currently assigned.",
            ResponseJson = JsonSerializer.Serialize(new
            {
                Items = new[] { new WrenResultItemDto { Title = selected.Title, Detail = "Currently assigned" } },
                _maintenanceAccess = new { RequestIds = new[] { selected.Id, other.Id }, HistoryIds = Array.Empty<long>() }
            })
        });
        await db.SaveChangesAsync();
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict));

        var response = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-report-follow-up", ConversationId = conversation.Id, VoiceMode = true,
            Message = draftStatusChange ? "This this issue is actually already complete. Let's go ahead and set this status to complete." :
                "Which property was it from?"
        });

        response.Success.Should().BeTrue(response.Message);
        response.Data!.VoiceReply.Should().Contain("Shannon House");
        if (draftStatusChange)
        {
            response.Data.PendingConfirmation.Should().NotBeNull();
            response.Data.Items.Should().Contain(item => item.Title == "New status" && item.Detail == "Resolved");
            selected.Status.Should().Be(EMaintenanceStatus.Assigned);
        }
        else
            response.Data.Content.Should().Be("That maintenance request is for Shannon House.");
    }

    [Fact]
    public async Task Chat_SpecificMaintenanceNavigation_ResolvesATitlePrefixAndTheRememberedOpenRequest()
    {
        await using var db = Db();
        SeedAuthority(db);
        var property = new Property { OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" };
        var otherProperty = new Property { OrganizationId = OrganizationId, LandlordId = UserId, Name = "Other property" };
        db.Properties.AddRange(property, otherProperty);
        await db.SaveChangesAsync();
        var selected = new MaintenanceRequest
        {
            OrganizationId = OrganizationId, PropertyId = property.Id,
            Title = "Loose front door knob - barely functional", Status = EMaintenanceStatus.Assigned
        };
        db.MaintenanceRequests.AddRange(selected, new MaintenanceRequest
        {
            OrganizationId = OrganizationId, PropertyId = otherProperty.Id,
            Title = "Loose front door weather stripping", Status = EMaintenanceStatus.Assigned
        });
        await db.SaveChangesAsync();
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), Mock.Of<IOpenAIService>(MockBehavior.Strict));

        var named = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-title-prefix", VoiceMode = true,
            Message = "Can we look at the loose front door knob maintenance request? Go to that specific page."
        });

        named.Success.Should().BeTrue(named.Message);
        named.Data!.Navigation.Should().NotBeNull();
        named.Data.Navigation!.Route.Should().Be($"/landlord/maintenance/{selected.Id}");
        named.Data.Navigation.Explicit.Should().BeTrue();

        var remembered = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = "maintenance-remembered-open-request", ConversationId = named.Data.ConversationId,
            VoiceMode = true, Message = "Let's go to that specific open maintenance."
        });

        remembered.Success.Should().BeTrue(remembered.Message);
        remembered.Data!.Navigation.Should().NotBeNull();
        remembered.Data.Navigation!.Route.Should().Be($"/landlord/maintenance/{selected.Id}");
        remembered.Data.Navigation.Explicit.Should().BeTrue();
    }

    [Fact]
    public async Task Chat_ContextualNewestLease_UsesTheResolvedPropertyScopeAndDoesNotUseAClientId()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 101, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" },
            new Property { Id = 102, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Other House" });
        db.Units.AddRange(
            new Unit { Id = 201, PropertyId = 101, Name = "Main" },
            new Unit { Id = 202, PropertyId = 102, Name = "Guest" });
        db.Leases.AddRange(
            new Lease { Id = 501, OrganizationId = OrganizationId, UnitId = 201 },
            new Lease { Id = 502, OrganizationId = OrganizationId, UnitId = 201 },
            new Lease { Id = 9999, OrganizationId = OrganizationId, UnitId = 202 });
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "contextual-newest-lease", ContextPropertyId = 101,
            Message = "Let's look at the most recently created lease."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation.Should().BeEquivalentTo(new WrenNavigationDto
        {
            Route = "/landlord/leases/502", Explicit = true
        });
        result.Data.Sources.Should().ContainSingle(source => source.Kind == "leases-applications");
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_ContextualSoleListing_OpensTheVerifiedRecordButAmbiguityAsksInstead()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 101, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" },
            new Property { Id = 102, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Other House" });
        db.Listings.AddRange(
            new Listing { Id = 301, OrganizationId = OrganizationId, PropertyId = 101, CreatedBy = UserId, CreatedAt = DateTime.UtcNow },
            new Listing { Id = 302, OrganizationId = OrganizationId, PropertyId = 102, CreatedBy = UserId, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var sole = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "contextual-sole-listing", ContextPropertyId = 101, Message = "View the listing."
        });
        var ambiguous = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "contextual-ambiguous-listing", Message = "View the listing."
        });

        sole.Success.Should().BeTrue(sole.Message);
        sole.Data!.Navigation!.Route.Should().Be("/landlord/listings/301");
        ambiguous.Success.Should().BeTrue(ambiguous.Message);
        ambiguous.Data!.Navigation.Should().BeNull();
        ambiguous.Data.Content.Should().Contain("more than one listing");
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_ContextualConditionReport_UsesTheEditableChecklistRoute()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" });
        db.Units.Add(new Unit { Id = 201, PropertyId = 101, Name = "Main" });
        db.Checklists.Add(new Checklist
        {
            Id = 401, OrganizationId = OrganizationId, LandlordId = UserId, PropertyId = 101, UnitId = 201,
            Title = "Move-in condition report", ChecklistType = brownstone_hub_api.Enums.ETenantDocumentType.ConditionReport, CreatedAt = DateTime.UtcNow
        });
        db.LeaseTransitionChecklists.Add(new LeaseTransitionChecklist
        {
            Id = 402, OrganizationId = OrganizationId, LandlordId = UserId, PropertyId = 101, UnitId = 201,
            ConditionReportId = 401, CreatedAt = DateTime.UtcNow.AddMinutes(1)
        });
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "contextual-condition-report", ContextPropertyId = 101, Message = "Open the condition report."
        });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Navigation!.Route.Should().Be("/landlord/checklists/property/101/unit/201/checklist/401");
        model.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Chat_ContextualNewestApplicationAndExpense_UseVerifiedDetailRoutes()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property { Id = 101, OrganizationId = OrganizationId, LandlordId = UserId, Name = "Shannon House" });
        db.RentalApplications.Add(new RentalApplication
        {
            Id = 601, OrganizationId = OrganizationId, PropertyId = 101, LandlordId = UserId,
            FirstName = "Applicant", LastName = "One", Email = "applicant@example.test", CreatedAt = DateTime.UtcNow
        });
        db.Expenses.Add(new Expense
        {
            Id = 701, OrganizationId = OrganizationId, PropertyId = 101, LandlordId = UserId,
            Name = "Door repair", Category = "Repairs", Amount = 100m, ExpenseDate = DateTime.UtcNow.Date,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        var service = Service(db, Mock.Of<IPropertyRepository>(MockBehavior.Strict), model.Object);

        var application = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "contextual-newest-application", ContextPropertyId = 101,
            Message = "Open the latest application."
        });
        var expense = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "contextual-newest-expense", ContextPropertyId = 101,
            Message = "Open the latest expense."
        });

        application.Success.Should().BeTrue(application.Message);
        application.Data!.Navigation!.Route.Should().Be("/landlord/listings?tab=applications&applicationId=601");
        expense.Success.Should().BeTrue(expense.Message);
        expense.Data!.Navigation!.Route.Should().Be("/landlord/finances?tab=expenses&expenseId=701");
        model.VerifyNoOtherCalls();
    }

    private static void SeedAuthority(DataContext db)
    {
        db.Organizations.Add(new Organization { Id = OrganizationId, Name = "Current Org", IsActive = true });
        db.Organizations.Add(new Organization { Id = 999, Name = "Other Org", IsActive = true });
        db.Users.Add(new User { Id = UserId, FirstName = "Wren", Email = "wren-source@example.test" });
        db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = OrganizationId,
            UserId = UserId,
            Role = "Viewer",
            IsActive = true
        });
        db.Properties.Add(new Property
        {
            OrganizationId = 999,
            LandlordId = UserId,
            Name = "Cross Org Secret Property",
            StreetAddress = "1600 Pennsylvania Avenue"
        });
        db.SaveChanges();
    }

    private static DataContext Db() => new(new DbContextOptionsBuilder<DataContext>()
        .UseInMemoryDatabase($"wren-sources-{Guid.NewGuid()}", options => options.EnableNullChecks(false))
        .Options);

    private static AICopilotService Service(DataContext db, IPropertyRepository properties, IOpenAIService model,
        ILeaseRepository? leases = null, IPaymentRepository? payments = null, IRentCollectionService? rentCollection = null,
        IPaymentService? paymentService = null, IMaintenanceRequestApiService? maintenanceApi = null,
        IMaintenanceCommandExecutor? maintenanceCommands = null, IUserRepository? users = null) => new(
        properties,
        Mock.Of<ITenantRepository>(),
        leases ?? Mock.Of<ILeaseRepository>(),
        payments ?? Mock.Of<IPaymentRepository>(),
        Mock.Of<IMaintenanceRequestRepository>(),
        Mock.Of<IApplicationRepository>(),
        Mock.Of<IChecklistRepository>(),
        Mock.Of<IConversationRepository>(),
        Mock.Of<IActionSuppressionService>(),
        users ?? Mock.Of<IUserRepository>(),
        db,
        model,
        NullLogger<AICopilotService>.Instance,
        rentCollection ?? Mock.Of<IRentCollectionService>(MockBehavior.Strict), maintenanceApi, maintenanceCommands, paymentService);
}
