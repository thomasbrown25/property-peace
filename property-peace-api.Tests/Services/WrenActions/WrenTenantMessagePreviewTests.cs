using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Lease;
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
using brownstone_hub_api.Services.EmailService;
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.RentCollectionService;
using brownstone_hub_api.Services.SmsService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenTenantMessagePreviewTests
{
    [Fact]
    public async Task NamedOverdueEmailUsesThatPropertyEvenWhileViewingAnotherLease()
    {
        await using var fixture = new Fixture();
        fixture.OverdueAmount = 1200m;
        fixture.RentTenantFirstName = " Casey ";
        fixture.RentTenantLastName = " Example  ";
        var draft = await fixture.Chat("Draft an email to the tenant at Edgemont about overdue rent.",
            pinProperty: false, contextPropertyId: 302, contextLeaseId: 502);
        Assert.Equal("Casey Example", draft.TenantMessageDraft?.RecipientName);
        Assert.StartsWith("Hello Casey,", draft.TenantMessageDraft?.Message);
        Assert.Contains("$1,200 in overdue rent shown on your lease at Edgemont", draft.TenantMessageDraft?.Message);
        Assert.Contains("Draft only. Nothing was sent.", draft.Content);
        Assert.Null(draft.PendingConfirmation);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Draft an email to Casey Example about his overdue rent.", false)]
    [InlineData("Draft a message to Casey Example about his overdue rent.", false)]
    [InlineData("Draft a message to Casey Example regarding their past-due rent.", false)]
    [InlineData("Could you write an email to Casey Example about their late rent?", false)]
    [InlineData("Draft an email to Casey Example asking him to pay the $1,200 overdue rent.", true)]
    [InlineData("Draft an email to Casey Example about the overdue rent at Edgemont.", false)]
    [InlineData("Draft an email to Casey Example asking him to pay the $1,200 overdue rent for Edgemont.", true)]
    [InlineData("Write an email to Casey Example asking him to pay the $1,200 overdue rent for Edgemont.", true)]
    [InlineData("Write an email to Casey Example asking him to pay the $50 overdue rent for Edgemont.", true)]
    public async Task NamedTenantOverdueEmailUsesVerifiedRentFactsAndStaysADraft(string request, bool requestsPayment)
    {
        await using var fixture = new Fixture();
        fixture.OverdueAmount = 1200m;

        var draft = await fixture.Chat(request,
            pinProperty: false, contextPropertyId: 302, contextLeaseId: 502);

        Assert.Equal("Casey Example", draft.TenantMessageDraft?.RecipientName);
        Assert.StartsWith("Hello Casey,", draft.TenantMessageDraft?.Message);
        Assert.Contains("$1,200 in overdue rent shown on your lease at Edgemont", draft.TenantMessageDraft?.Message);
        Assert.DoesNotContain("$50", draft.TenantMessageDraft?.Message);
        if (requestsPayment)
        {
            var deadline = DateTime.UtcNow.Date.AddDays(7).ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture);
            Assert.Contains($"I’m requesting payment of $1,200 by {deadline}.", draft.TenantMessageDraft?.Message);
        }
        else
            Assert.DoesNotContain("I’m requesting payment", draft.TenantMessageDraft?.Message);
        Assert.Contains("Draft only. Nothing was sent.", draft.Content);
        Assert.Null(draft.PendingConfirmation);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Please write the email asking him to pay the $50 overdue rent.", true)]
    [InlineData("Please write the email… $50 overdue rent.", false)]
    public async Task FollowUpKeepsTheVerifiedRecipientAndBalance(string request, bool asksForPayment)
    {
        await using var fixture = new Fixture();
        fixture.OverdueAmount = 1200m;
        var first = await fixture.Chat("Draft an email to Casey Example about his overdue rent.", pinProperty: false);

        var followUp = await fixture.Chat(request, first.ConversationId);

        Assert.Equal("Casey Example", followUp.TenantMessageDraft?.RecipientName);
        Assert.Contains("$1,200 in overdue rent", followUp.TenantMessageDraft?.Message);
        Assert.Equal(asksForPayment, followUp.TenantMessageDraft!.Message.Contains("I’m requesting payment of $1,200 by"));
        Assert.DoesNotContain("$50", followUp.TenantMessageDraft?.Message);
        Assert.Null(followUp.PendingConfirmation);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NamedDraftAsksForAPropertyWhenMoreThanOneOverdueLeaseMatches()
    {
        await using var fixture = new Fixture();
        fixture.Db.Properties.Add(new Property { Id = 302, OrganizationId = 101, LandlordId = 201, Name = "Maple" });
        await fixture.Db.SaveChangesAsync();
        fixture.OtherRentRecords.Add(new()
        {
            LeaseId = 502, PropertyId = 302, RentDueIsOverdue = true, OverdueAmount = 500m,
            Tenants = [new() { Id = 602, Firstname = "Casey", Lastname = "Example", IsActive = true }]
        });

        var result = await fixture.Chat("Draft an email to Casey Example about their overdue rent.", pinProperty: false);

        Assert.Contains("Include the tenant’s full name and the property", result.Content);
        Assert.Null(result.TenantMessageDraft);
        Assert.Null(result.PendingConfirmation);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Send this draft by email", "email")]
    [InlineData("Send this draft by text", "text")]
    public async Task PreviewAsksToSendOneExactDraftThroughOneExplicitChannel(string request, string label)
    {
        await using var fixture = new Fixture();
        var draft = await fixture.Chat("draft a message to Casey saying the plumber is running late.");
        var preview = await fixture.Chat(request, draft.ConversationId);

        Assert.Equal("Send it?", preview.PendingConfirmation?.Prompt);
        Assert.Contains("Casey Example", preview.Content, StringComparison.Ordinal);
        Assert.Contains(label, preview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("The plumber is running late.", preview.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("casey@example.test", preview.Content, StringComparison.OrdinalIgnoreCase);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Send this draft")]
    [InlineData("Send this draft by text and email")]
    public async Task PreviewRequiresOneChannel(string request)
    {
        await using var fixture = new Fixture();
        var draft = await fixture.Chat("draft a message to Casey saying the plumber is running late.");
        var response = await fixture.Chat(request, draft.ConversationId);

        Assert.Null(response.PendingConfirmation);
        Assert.Contains("email", response.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("text", response.Content, StringComparison.OrdinalIgnoreCase);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(WrenTenantMessageSubmissionStatus.Accepted, "completed", "provider accepted")]
    [InlineData(WrenTenantMessageSubmissionStatus.Failed, "failed", "did not accept")]
    [InlineData(WrenTenantMessageSubmissionStatus.Unknown, "unknown", "outcome is unknown")]
    public async Task ConfirmationSubmitsExactlyTheApprovedMessageAtMostOnce(WrenTenantMessageSubmissionStatus outcome,
        string status, string explanation)
    {
        await using var fixture = new Fixture();
        var preview = await fixture.Preview();
        var approved = Assert.IsType<WrenTenantMessageDraftDto>(preview.TenantMessageDraft);
        WrenTenantMessageSendRequest? submitted = null;
        fixture.Sender.Setup(sender => sender.SendAsync(It.IsAny<WrenTenantMessageSendRequest>(), It.IsAny<CancellationToken>()))
            .Callback<WrenTenantMessageSendRequest, CancellationToken>((request, _) => submitted = request)
            .ReturnsAsync(new WrenTenantMessageSubmission(outcome));

        var first = await fixture.Resolve(preview, confirm: true);
        var replay = await fixture.Resolve(preview, confirm: true);
        var conversation = await fixture.ReadConversation(preview.ConversationId);
        var storedPreview = Assert.Single(conversation.Messages, message => message.Id == preview.AssistantMessageId);

        Assert.Equal(status, first.Status);
        Assert.Equal(status, replay.Status);
        Assert.Contains(explanation, first.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(status, storedPreview.PendingConfirmation?.Status);
        Assert.Contains(explanation, storedPreview.Content, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(submitted);
        Assert.Equal(approved.Message, submitted.Message);
        Assert.Equal("email", submitted.Channel);
        Assert.Equal(601, submitted.TenantId);
        fixture.Sender.Verify(sender => sender.SendAsync(It.IsAny<WrenTenantMessageSendRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("decline", "declined")]
    [InlineData("edit", "stale")]
    [InlineData("destination", "denied")]
    [InlineData("channel", "stale")]
    [InlineData("balance", "denied")]
    [InlineData("expired", "expired")]
    [InlineData("permission", "denied")]
    public async Task AnObsoleteOrDeclinedApprovalCannotSend(string change, string status)
    {
        await using var fixture = new Fixture();
        var preview = await fixture.Preview(rent: change == "balance");
        var confirmation = Assert.IsType<WrenPendingConfirmationDto>(preview.PendingConfirmation);
        switch (change)
        {
            case "decline":
                await fixture.Resolve(preview, confirm: false);
                break;
            case "edit":
                await fixture.Chat("Replace the draft with:\nThe plumber will contact you directly.", preview.ConversationId);
                break;
            case "destination":
                (await fixture.Db.Tenants.SingleAsync()).Email = "different@example.test";
                await fixture.Db.SaveChangesAsync();
                break;
            case "channel":
                var replacement = await fixture.Chat("Send this draft by text", preview.ConversationId);
                Assert.NotEqual(confirmation.Id, Assert.IsType<WrenPendingConfirmationDto>(replacement.PendingConfirmation).Id);
                break;
            case "balance":
                fixture.OverdueAmount = 50m;
                break;
            case "expired":
                (await fixture.Db.WrenActionConfirmations.SingleAsync(item => item.Id == confirmation.Id)).ExpiresAt =
                    DateTime.UtcNow.AddMinutes(-1);
                await fixture.Db.SaveChangesAsync();
                break;
            case "permission":
                (await fixture.Db.OrganizationMembers.SingleAsync()).CanManageTenants = false;
                await fixture.Db.SaveChangesAsync();
                break;
        }

        Assert.Equal(status, (await fixture.Resolve(preview, confirm: true)).Status);
        fixture.Sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("email")]
    [InlineData("sms")]
    public async Task AdapterPreservesUnknownProviderOutcomes(string channel)
    {
        const string body = "Line one.\n\nLine two.";
        const string token = "wren-demo";
        var sms = new Mock<ISmsService>(MockBehavior.Strict);
        var email = new Mock<IEmailService>(MockBehavior.Strict);
        sms.Setup(provider => provider.SubmitSmsAsync("+12025550140", body, It.IsAny<CancellationToken>(), null, token))
            .ReturnsAsync(new SmsSubmissionResult(false, "fake", null, SmsSubmissionResult.UnknownOutcomeErrorCode));
        email.Setup(provider => provider.SubmitEmailAsync("casey@example.test", It.IsAny<string>(), It.IsAny<string>(), body,
            null, It.IsAny<CancellationToken>(), token))
            .ReturnsAsync(new EmailSubmissionResult(false, "fake", null, EmailSubmissionResult.UnknownOutcomeErrorCode));
        var sender = new WrenTenantMessageSender(sms.Object, email.Object);

        var result = await sender.SendAsync(new(101, 601, channel, channel == "sms" ? "+12025550140" : "casey@example.test", body, token));

        Assert.Equal(WrenTenantMessageSubmissionStatus.Unknown, result.Status);
    }

    [Fact]
    public async Task AnUnchangedOverdueRentDraftCanSend()
    {
        await using var fixture = new Fixture();
        var preview = await fixture.Preview(rent: true);
        fixture.Sender.Setup(sender => sender.SendAsync(It.IsAny<WrenTenantMessageSendRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WrenTenantMessageSubmission.Accepted("fake", "demo"));

        Assert.Equal("completed", (await fixture.Resolve(preview, confirm: true)).Status);
        fixture.Sender.Verify(sender => sender.SendAsync(It.IsAny<WrenTenantMessageSendRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentResolutionCannotResubmitOrOverrideTheClaim(bool secondConfirms)
    {
        await using var database = await WrenChatRelationalAdversarialTests.RelationalDatabase.CreateAsync();
        await using var setup = database.Context();
        await setup.Database.ExecuteSqlRawAsync("""
            ALTER TABLE Tenants ADD COLUMN Email TEXT;
            ALTER TABLE Tenants ADD COLUMN PhoneNumber TEXT;
            ALTER TABLE Units ADD COLUMN OrganizationId INTEGER;
            CREATE TABLE Leases (Id INTEGER PRIMARY KEY, UnitId INTEGER NOT NULL, OrganizationId INTEGER,
                IsActive INTEGER NOT NULL, IsDeleted INTEGER NOT NULL);
            CREATE TABLE TenantLeases (TenantId INTEGER NOT NULL, LeaseId INTEGER NOT NULL);
            UPDATE OrganizationMembers SET Role = 'Manager', CanManageLeases = 1, CanManageTenants = 1
                WHERE OrganizationId = 101 AND UserId = 201;
            INSERT INTO Properties (Id, OrganizationId, IsDeleted, Name, StreetAddress, City, State, ZipCode)
                VALUES (301, 101, 0, 'Edgemont', '10 Edgemont Rd', 'Charlotte', 'NC', '28201');
            INSERT INTO Units (Id, PropertyId, Name) VALUES (401, 301, 'Unit A');
            INSERT INTO Leases VALUES (501, 401, 101, 1, 0);
            INSERT INTO Tenants VALUES (601, 101, 0, 'Casey', 'Example', 'casey@example.test', '+12025550140');
            INSERT INTO TenantLeases VALUES (601, 501);
            """);
        await using var first = new Fixture(database.Context());
        await using var second = new Fixture(database.Context(), first.Sender);
        var preview = await first.Preview();
        var enteredProvider = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providerResult = new TaskCompletionSource<WrenTenantMessageSubmission>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Sender.Setup(sender => sender.SendAsync(It.IsAny<WrenTenantMessageSendRequest>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                enteredProvider.TrySetResult();
                return providerResult.Task;
            });

        var sending = first.Resolve(preview, confirm: true);
        try
        {
            var firstToFinish = await Task.WhenAny(enteredProvider.Task, sending).WaitAsync(TimeSpan.FromSeconds(10));
            if (firstToFinish == sending) Assert.Equal("submitting", (await sending).Status);
            Assert.Equal("submitting", (await second.Resolve(preview, secondConfirms)).Status);
        }
        finally
        {
            providerResult.TrySetResult(WrenTenantMessageSubmission.Accepted("fake", "demo"));
        }
        Assert.Equal("completed", (await sending).Status);
        first.Sender.Verify(sender => sender.SendAsync(It.IsAny<WrenTenantMessageSendRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        private readonly DataContext _db;
        private readonly AICopilotService _service;
        public Mock<IWrenTenantMessageSender> Sender { get; }
        public DataContext Db => _db;
        public decimal OverdueAmount { get; set; } = 125m;
        public string RentTenantFirstName { get; set; } = "Casey";
        public string RentTenantLastName { get; set; } = "Example";
        public List<RentRecordDto> OtherRentRecords { get; } = [];

        public Fixture(DataContext? context = null, Mock<IWrenTenantMessageSender>? sender = null)
        {
            Sender = sender ?? new(MockBehavior.Strict);
            _db = context ?? new(new DbContextOptionsBuilder<DataContext>()
                .UseInMemoryDatabase($"wren-tenant-preview-{Guid.NewGuid()}", options => options.EnableNullChecks(false)).Options);
            if (context == null) SeedMemory();
            var leases = new Mock<ILeaseRepository>(MockBehavior.Strict);
            leases.Setup(repository => repository.GetLeasesByOrganizationId(101, false)).ReturnsAsync(
            [
                new LoadLeaseDto
                {
                    Id = 501, PropertyId = 301, OrganizationId = 101, IsActive = true,
                    Tenants = [new() { Id = 601, Firstname = "Casey", Lastname = "Example", IsActive = true }]
                }
            ]);
            var collections = new Mock<IRentCollectionService>(MockBehavior.Strict);
            collections.Setup(source => source.GetRentCollection(101, It.Is<long?>(property => property == null || property == 301), null, true, null))
                .ReturnsAsync((long organization, long? property, long? lease, bool lifetime, DateTime? month) =>
                    ServiceResponse<RentCollectionResponseDto>.CreateSuccess(new()
                {
                    RentRecords = [new() { LeaseId = 501, PropertyId = 301, PropertyName = "Edgemont", RentDueIsOverdue = true,
                        OverdueAmount = OverdueAmount, Tenants = [new() { Id = 601, Firstname = RentTenantFirstName,
                            Lastname = RentTenantLastName, IsActive = true }] }, .. OtherRentRecords.Where(record =>
                                property == null || record.PropertyId == property)]
                }));
            _service = new AICopilotService(Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), leases.Object,
                Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
                Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
                Mock.Of<IUserRepository>(), _db, new Mock<IOpenAIService>(MockBehavior.Strict).Object,
                NullLogger<AICopilotService>.Instance, collections.Object, tenantMessageSender: Sender.Object);
        }

        private void SeedMemory()
        {
            _db.Organizations.Add(new Organization { Id = 101, Name = "Preview demo", IsActive = true });
            _db.Users.Add(new User { Id = 201, FirstName = "Landlord", Email = "landlord@example.test" });
            _db.OrganizationMembers.Add(new OrganizationMember
            {
                OrganizationId = 101, UserId = 201, Role = "Manager", IsActive = true,
                CanManageLeases = true, CanManageTenants = true
            });
            _db.Properties.Add(new Property { Id = 301, OrganizationId = 101, LandlordId = 201, Name = "Edgemont" });
            _db.Units.Add(new Unit { Id = 401, PropertyId = 301, Name = "Unit A" });
            _db.Leases.Add(new Lease { Id = 501, UnitId = 401, OrganizationId = 101 });
            _db.Tenants.Add(new Tenant
            {
                Id = 601, OrganizationId = 101, Firstname = "Casey", Lastname = "Example",
                Email = "casey@example.test", PhoneNumber = "+12025550140"
            });
            _db.TenantLeases.Add(new TenantLease { TenantId = 601, LeaseId = 501 });
            _db.SaveChanges();
        }

        public async Task<WrenChatResponseDto> Preview(bool rent = false)
        {
            var draft = await Chat(rent ? "Follow up with the Edgemont tenant about rent." :
                "Draft a message to Casey saying the plumber is running late.");
            return await Chat("Send this draft by email", draft.ConversationId);
        }

        public async Task<WrenConfirmationResultDto> Resolve(WrenChatResponseDto preview, bool confirm)
        {
            var id = Assert.IsType<WrenPendingConfirmationDto>(preview.PendingConfirmation).Id;
            _db.ChangeTracker.Clear();
            var result = confirm ? await _service.ConfirmActionAsync(101, 201, id) :
                await _service.DeclineConfirmationAsync(101, 201, id);
            Assert.True(result.Success, result.Message);
            return Assert.IsType<WrenConfirmationResultDto>(result.Data);
        }

        public async Task<WrenConversationDto> ReadConversation(long conversationId)
        {
            var result = await _service.GetConversationAsync(101, 201, conversationId);
            Assert.True(result.Success, result.Message);
            return Assert.IsType<WrenConversationDto>(result.Data);
        }

        public async Task<WrenChatResponseDto> Chat(string message, long? conversationId = null, bool pinProperty = true,
            long? contextPropertyId = null, long? contextLeaseId = null)
        {
            var result = await _service.ChatAsync(101, 201, new WrenChatRequestDto
            {
                ClientRequestId = $"tenant-preview-{Guid.NewGuid():N}",
                ConversationId = conversationId, PropertyId = conversationId is null && pinProperty ? 301 : null,
                ContextPropertyId = contextPropertyId, ContextLeaseId = contextLeaseId, ClientTimeZone = "Etc/UTC", Message = message
            });
            Assert.True(result.Success, result.Message);
            return Assert.IsType<WrenChatResponseDto>(result.Data);
        }

        public ValueTask DisposeAsync() => _db.DisposeAsync();
    }
}
