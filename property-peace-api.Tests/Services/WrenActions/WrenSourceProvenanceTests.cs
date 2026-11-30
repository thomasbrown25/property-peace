using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Dtos.Property;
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
using brownstone_hub_api.Services.Maintenance;
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.PaymentService;
using brownstone_hub_api.Services.RentCollectionService;
using brownstone_hub_api.Services.WrenActions;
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
    [InlineData("What can you do right now?", "Viewer", true, true, true, false, false)]
    [InlineData("How can you help me right now?", "Manager", true, false, true, true, false)]
    [InlineData("What can Wren AI actually do in this workspace?", "Manager", false, true, true, false, true)]
    [InlineData("What are your capabilities?", "Owner", false, false, true, true, true)]
    [InlineData("What can you do for me?", "Owner", false, false, false, false, false)]
    public async Task Chat_CapabilityQuestion_UsesCurrentPermissionsAndAvailableExecutors(string question, string role,
        bool canManageMaintenance, bool canManageBilling, bool hasExecutor, bool offersMaintenance, bool offersPayments)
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
        content.Contains("create maintenance requests", StringComparison.OrdinalIgnoreCase).Should().Be(offersMaintenance);
        content.Contains("record manual rent payments", StringComparison.OrdinalIgnoreCase).Should().Be(offersPayments);
        content.Contains("With your confirmation", StringComparison.OrdinalIgnoreCase).Should().Be(offersMaintenance || offersPayments);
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
    public async Task Chat_OverdueRentStatusRequest_UsesCanonicalRentCollection(
        string question, int overdueAmount, bool usePageProperty, bool namesProperty)
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.Add(new Property
        {
            Id = 101,
            OrganizationId = OrganizationId,
            LandlordId = UserId,
            Name = "2325 W Arbors Dr",
            StreetAddress = "2325 W Arbors Dr"
        });
        db.SaveChanges();

        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        if (namesProperty)
            properties.Setup(repository => repository.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(
                [new() { Id = 101, OrganizationId = OrganizationId, Name = "2325 W Arbors Dr", StreetAddress = "2325 W Arbors Dr" }]);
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
                        LeaseId = 501, PropertyId = 101, PropertyName = "2325 W Arbors Dr", UnitName = "Unit 1",
                        RentDue = 1500m, RentDueIsOverdue = overdueAmount > 0, OverdueAmount = overdueAmount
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
            data.Content.Should().ContainAll("2325 W Arbors Dr", "$1,275");
            data.VoiceReply.Should().Contain("$1,275");
            data.Items.Should().ContainSingle(item => item.Title == "2325 W Arbors Dr" && item.Value == "$1,275");
        }
        else
        {
            data.Content.Should().Contain("have overdue rent right now");
            data.Content.Should().NotContain("$1,500");
            data.Items.Should().BeEmpty();
        }
        data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Overdue leases", Value = overdueAmount > 0 ? "1" : "0" });
        data.Metrics.Should().ContainEquivalentOf(new WrenMetricDto { Label = "Total overdue", Value = $"{overdueAmount}.00", Money = true });
        data.Sources.Should().ContainSingle(source => source.Kind == "rent-collection" && source.WorkflowRoute == "/landlord/leases?view=overdue");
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
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(
                It.Is<string>(prompt => prompt.Contains("Match the user's conversational energy") &&
                    prompt.Contains("Trusted data (bounded and role-authorized): {}")), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "Hey, what's up? How can I help you today?"
            }));
        var service = Service(db, properties.Object, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto { ClientRequestId = "casual-greeting-001", Message = "yo" });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Be("Hey, what's up? How can I help you today?");
        result.Data.Sources.Should().BeEmpty();
        result.Data.Metrics.Should().BeEmpty();
        result.Data.Items.Should().BeEmpty();
        properties.VerifyNoOtherCalls();
        model.VerifyAll();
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
            new WrenChatRequestDto { ClientRequestId = "source-provenance-001", Message = "Give me a portfolio summary" });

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
    [InlineData("Going well. Can you give me a status update on the Shannon House property?", true, null)]
    [InlineData("Status update for Shannon House, please.", false, 102L)]
    [InlineData("Can you give me a status update on this property?", true, 101L)]
    public async Task Chat_PropertyStatusUpdate_ReadsOnlyTheRequestedPropertyInAnExistingGeneralChat(string message, bool voiceMode, long? contextPropertyId)
    {
        await using var db = Db();
        SeedAuthority(db);
        (await db.OrganizationMembers.SingleAsync()).CanManageMaintenance = true;
        var shannon = new Property { Id = 101, OrganizationId = OrganizationId, Name = "Shannon House Property" };
        var other = new Property { Id = 102, OrganizationId = OrganizationId, Name = "Other Property" };
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Existing chat" };
        db.Properties.AddRange(shannon, other);
        db.WrenConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.MaintenanceRequests.AddRange(
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = shannon.Id, Title = "Open sink repair", Status = EMaintenanceStatus.Assigned },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = shannon.Id, Title = "Completed roof work", Status = EMaintenanceStatus.Resolved },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = other.Id, Title = "Other property repair", Status = EMaintenanceStatus.Assigned });
        await db.SaveChangesAsync();

        var properties = new Mock<IPropertyRepository>(MockBehavior.Strict);
        properties.Setup(x => x.GetPropertiesByOrganizationId(OrganizationId)).ReturnsAsync(
        [
            new LoadPropertyDto { Id = shannon.Id, OrganizationId = OrganizationId, Name = shannon.Name, Units = [new() { RentAmount = 1715 }] },
            new LoadPropertyDto { Id = other.Id, OrganizationId = OrganizationId, Name = other.Name, Units = [new() { RentAmount = 2845 }] }
        ]);
        var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
        leases.Setup(x => x.GetLeasesByOrganizationId(OrganizationId, false)).ReturnsAsync(
        [
            new LoadLeaseDto { Id = 301, PropertyId = shannon.Id, IsActive = true, RentAmount = 1875 },
            new LoadLeaseDto { Id = 302, PropertyId = other.Id, IsActive = true, RentAmount = 2650 }
        ]);
        var payments = new Mock<IPaymentRepository>(MockBehavior.Strict);
        payments.Setup(x => x.GetLifetimeRentPaymentsByOrganizationId(OrganizationId)).ReturnsAsync(
        [
            new LoadPaymentDto { LeaseId = 301, PropertyId = shannon.Id, Amount = 1125, Status = "Completed" },
            new LoadPaymentDto { LeaseId = 302, PropertyId = other.Id, Amount = 2460, Status = "Completed" }
        ]);
        const string answer = "This property has one active lease at $1,875 and an open sink repair.";
        string? modelPrompt = null;
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .Callback<string, int>((prompt, _) => modelPrompt = prompt)
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new() { Content = answer }));
        var service = Service(db, properties.Object, model.Object, leases.Object, payments.Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new WrenChatRequestDto
            {
                ClientRequestId = "property-status", ConversationId = conversation.Id, Message = message, VoiceMode = voiceMode,
                ContextPropertyId = contextPropertyId
            });

        result.Success.Should().BeTrue();
        result.Data!.Content.Should().Be(answer);
        result.Data.Sources.Select(source => source.Kind).Should().BeEquivalentTo(["portfolio", "rent-payments", "maintenance"]);
        result.Data.VoiceReply.Should().Be(voiceMode ? answer : null);
        modelPrompt.Should().ContainAll("Selected property only", "1715", "1875", "1125", "Open sink repair");
        modelPrompt.Should().NotContainAny("Shannon House", "2845", "2650", "2460", "Other property repair", "Completed roof work");
        (await db.WrenConversations.SingleAsync()).PropertyId.Should().BeNull();
        properties.Verify(x => x.GetPropertiesByOrganizationId(OrganizationId), Times.Once);
    }

    [Theory]
    [InlineData("Give me a status update on Cross Org Secret", "couldn't match")]
    [InlineData("Give me a status update on Shannon House", "more than one property")]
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task Chat_UrgentMaintenance_ProvidesAuthorizedDetailsAndRechecksAccessOnRead(bool propertyScoped)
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
            PreferredWindows = [new() { StartsAtUtc = actionDeadline, EndsAtUtc = actionDeadline.AddHours(2), AccessInstructions = "Use hidden spare key 8263" }],
            Estimates = [new() { Status = MaintenanceEstimateStatus.Submitted, Amount = 125, Scope = "Replace supply line" }],
            Attachments = [new() { LifecycleState = MaintenanceAttachmentLifecycleState.Active, MediaType = MaintenanceAttachmentMediaType.Photo,
                Purpose = MaintenanceAttachmentPurpose.Intake, FileName = "private-photo.jpg", BlobName = "private-blob-path" }]
        };
        db.MaintenanceRequests.AddRange(request,
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = otherProperty.Id, Priority = EMaintenancePriority.High, Title = "Outside selected property" },
            new MaintenanceRequest { OrganizationId = OrganizationId, PropertyId = property.Id, Priority = EMaintenancePriority.High, Status = EMaintenanceStatus.Resolved, Title = "Previously resolved leak" },
            new MaintenanceRequest { OrganizationId = 999, PropertyId = (await db.Properties.SingleAsync(item => item.OrganizationId == 999)).Id,
                Priority = EMaintenancePriority.High, Title = "Other organization report" });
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
        var chat = new WrenChatRequestDto { ClientRequestId = "urgent-maintenance-details", Message = "Summarize urgent maintenance.",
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
            Message = draftStatusChange ? "I think that one's already complete. Can you just set the status to complete for me?" :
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
        IMaintenanceCommandExecutor? maintenanceCommands = null) => new(
        properties,
        Mock.Of<ITenantRepository>(),
        leases ?? Mock.Of<ILeaseRepository>(),
        payments ?? Mock.Of<IPaymentRepository>(),
        Mock.Of<IMaintenanceRequestRepository>(),
        Mock.Of<IApplicationRepository>(),
        Mock.Of<IChecklistRepository>(),
        Mock.Of<IConversationRepository>(),
        Mock.Of<IActionSuppressionService>(),
        Mock.Of<IUserRepository>(),
        db,
        model,
        NullLogger<AICopilotService>.Instance,
        rentCollection ?? Mock.Of<IRentCollectionService>(MockBehavior.Strict), maintenanceApi, maintenanceCommands, paymentService);
}
