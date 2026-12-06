using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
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
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenChatIdempotencyTests
{
    private const long OrganizationId = 901;
    private const long UserId = 902;

    [Fact]
    public async Task Chat_RequiresStableBoundedClientRequestId()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Mock.Of<IOpenAIService>());

        var missing = await service.ChatAsync(OrganizationId, UserId, new() { Message = "portfolio" });
        var malformed = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "spaces are unsafe", Message = "portfolio" });

        missing.Success.Should().BeFalse();
        missing.StatusCode.Should().Be(400);
        malformed.Success.Should().BeFalse();
        malformed.StatusCode.Should().Be(400);
        db.WrenChatOperations.Should().BeEmpty();
    }

    [Fact]
    public async Task Chat_SameScopedKeyAndCanonicalPayload_ReplaysGeneratedTitleWithoutMessagesOrModelWork()
    {
        await using var db = Db();
        SeedAuthority(db);
        const string nextQuestion = "Want a breakdown by property?";
        var model = Model();
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "Portfolio answer", ConversationTitle = "Portfolio overview", FollowUpQuestion = nextQuestion
            }));
        var service = Service(db, model.Object);
        var request = new WrenChatRequestDto { ClientRequestId = "stable-chat-key-001", Message = "Describe my rental unit layouts" };

        var first = await service.ChatAsync(OrganizationId, UserId, request);
        var second = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = request.ClientRequestId, Message = $"  {request.Message}  " });

        first.Success.Should().BeTrue();
        first.Data!.ConversationTitle.Should().Be("Portfolio summary");
        first.Data.FollowUpQuestion.Should().Be(nextQuestion);
        second.Data.Should().BeEquivalentTo(first.Data);
        (await db.WrenMessages.CountAsync()).Should().Be(2);
        var operation = await db.WrenChatOperations.AsNoTracking().SingleAsync();
        operation.Status.Should().Be("completed");
        operation.ConversationId.Should().Be(first.Data!.ConversationId);
        operation.UserMessageId.Should().Be(first.Data.UserMessageId);
        operation.AssistantMessageId.Should().Be(first.Data.AssistantMessageId);
        operation.CompletedResponseJson.Should().NotBeNullOrWhiteSpace();
        model.Verify(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300), Times.Once);
        model.Verify(x => x.GenerateJsonAsync<WrenChatResponseDto>(
            It.Is<string>(prompt => prompt.Contains("Summarize the user's request")), 1800), Times.Once);

        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "More portfolio details", ConversationTitle = "Changed title"
            }));
        var followUp = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "stable-chat-follow-up-001",
            ConversationId = first.Data.ConversationId,
            Message = "Yes, please."
        });

        followUp.Data!.ConversationTitle.Should().Be("Portfolio summary");
        model.Verify(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(
            It.Is<string>(prompt => prompt.Contains("Want a breakdown by property")), 300), Times.Once);
        model.Verify(x => x.GenerateJsonAsync<WrenChatResponseDto>(
            It.Is<string>(prompt => prompt.Contains("Want a breakdown by property")), 1800), Times.Once);
        var persisted = (await service.GetConversationAsync(OrganizationId, UserId, first.Data.ConversationId)).Data!;
        persisted.Title.Should().Be("Portfolio summary");
        persisted.Messages.Single(message => message.Id == first.Data.AssistantMessageId).FollowUpQuestion.Should().Be(nextQuestion);
        followUp.Data.FollowUpQuestion.Should().BeNull();
        (await service.ListConversationsAsync(OrganizationId, UserId)).Data!.Should().ContainSingle()
            .Which.Title.Should().Be($"Portfolio summary · chat {first.Data.ConversationId}");
    }

    [Fact]
    public async Task Chat_SameScopedKeyWithDifferentPayload_Conflicts_AndScopeIsUniqueContract()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Model().Object);
        await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "stable-chat-key-002", Message = "Describe my rental unit layouts" });

        var conflict = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "stable-chat-key-002", Message = "Describe my lease renewal options" });

        conflict.Success.Should().BeFalse();
        conflict.StatusCode.Should().Be(409);
        (await db.WrenMessages.CountAsync()).Should().Be(2);
        var entity = db.Model.FindEntityType(typeof(WrenChatOperation))!;
        entity.GetIndexes().Should().Contain(index => index.IsUnique &&
            index.Properties.Select(x => x.Name).SequenceEqual(new[] { "OrganizationId", "UserId", "ClientRequestId" }));
    }

    [Fact]
    public async Task Chat_RepeatedNewChatQuestion_ReusesTheCurrentConversation()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Model().Object);

        var first = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "repeat-chat-question-001", Message = "Describe my rental unit layouts" });
        first.Success.Should().BeTrue();
        first.Data!.ConversationReused.Should().BeFalse();
        var originalConversationId = first.Data.ConversationId;
        var repeated = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "repeat-chat-question-002", Message = "Describe my rental unit layouts" });

        repeated.Success.Should().BeTrue();
        repeated.Data!.ConversationReused.Should().BeTrue();
        repeated.Data!.ConversationId.Should().Be(originalConversationId);
        (await db.WrenConversations.CountAsync()).Should().Be(1);
        (await db.WrenMessages.CountAsync()).Should().Be(4);
    }

    [Fact]
    public async Task Chat_ExplicitNewConversation_DoesNotReuseAnIdenticalLauncherQuestion()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Model().Object);
        var first = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "explicit-new-chat-001", Message = "Describe my rental unit layouts" });
        first.Success.Should().BeTrue();
        var originalConversationId = first.Data!.ConversationId;

        var fresh = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "explicit-new-chat-002", Message = "Describe my rental unit layouts", ForceNewConversation = true });

        fresh.Success.Should().BeTrue();
        fresh.Data!.ConversationReused.Should().BeFalse();
        fresh.Data.ConversationId.Should().NotBe(originalConversationId);
        var replay = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "explicit-new-chat-002", Message = "Describe my rental unit layouts", ForceNewConversation = true });
        replay.Data!.ConversationId.Should().Be(fresh.Data.ConversationId);
        var differentIntent = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "explicit-new-chat-002", Message = "Describe my rental unit layouts" });
        differentIntent.StatusCode.Should().Be(409);
        (await db.WrenConversations.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Chat_GenericModelReplyCannotSupplyDashboardReconciliation()
    {
        await using var db = Db();
        SeedAuthority(db);
        var model = Model();
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "Portfolio answer",
                DashboardReconciliation = new() { ScheduledRent = [new() { Title = "Unverified scheduled rent", Value = "$7" }] }
            }));
        var service = Service(db, model.Object);
        var reply = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "model-dashboard-rows-001", Message = "Describe my rental unit layouts" });

        reply.Success.Should().BeTrue(reply.Message);
        reply.Data!.DashboardReconciliation.Should().BeNull();
        var stored = await service.GetConversationAsync(OrganizationId, UserId, reply.Data.ConversationId);
        stored.Data!.Messages.Should().OnlyContain(message => message.DashboardReconciliation == null);
    }

    [Fact]
    public async Task Chat_RentStatusAliases_ReuseOnlyTheSafePortfolioConversation()
    {
        await using var db = Db();
        SeedAuthority(db);
        var reusable = new WrenConversation
        {
            OrganizationId = OrganizationId,
            UserId = UserId,
            Title = "Rent status",
            Messages =
            [
                new() { Role = "user", Content = "How much rent is overdue?" },
                new() { Role = "assistant", Content = "An earlier rent status reply.", ResponseJson = "{\"_serverReceiptKind\":\"overdue-rent-status-v2\"}" },
                // An ordinary follow-up must not prevent safe topic reuse.
                new() { Role = "user", Content = "Show the balances." },
                new() { Role = "assistant", Content = "The balances are listed above." }
            ]
        };
        var propertyConversation = new WrenConversation
        {
            OrganizationId = OrganizationId,
            UserId = UserId,
            PropertyId = 903,
            Title = "Rent status",
            Messages = [new() { Role = "user", Content = "How much rent is overdue?" }]
        };
        db.WrenConversations.AddRange(reusable, propertyConversation);
        await db.SaveChangesAsync();

        var rentCollection = new Mock<IRentCollectionService>(MockBehavior.Strict);
        rentCollection.Setup(x => x.GetRentCollection(OrganizationId, null, null, true, null))
            .ReturnsAsync(ServiceResponse<brownstone_hub_api.Dtos.RentCollection.RentCollectionResponseDto>.CreateSuccess(new()
            {
                RentRecords = []
            }));
        var service = Service(db, Model().Object, rentCollection.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "rent-status-alias-001", Message = "What is the current overdue rent status?"
        });

        result.Success.Should().BeTrue();
        result.Data!.ConversationReused.Should().BeTrue();
        result.Data.ConversationId.Should().Be(reusable.Id);
        result.Data.ConversationId.Should().NotBe(propertyConversation.Id);
    }

    [Fact]
    public async Task GetConversation_LegacyUnreliableAssistantReplies_AreMarkedForARetry()
    {
        await using var db = Db();
        SeedAuthority(db);
        var conversation = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Rent status" };
        db.WrenConversations.Add(conversation);
        db.WrenMessages.AddRange(
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "[ADDRESS] $4,500" },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "I couldn't generate a complete answer right now. Your message was saved, and no property records were changed." },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "I'm Percy, your property assistant." },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "Rent collection is unavailable." },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "A legacy rent snapshot.", ResponseJson = "{\"_serverReceiptKind\":\"overdue-rent-status-v2\"}" },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "A legacy finance snapshot.", ResponseJson = "{\"_serverReceiptKind\":\"finances-read-v1\"}" },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "Your portfolio has 13 units." },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "I can’t determine which leases are overdue." },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "The request list includes 11 of 22 matching requests. MR-2026-0020 and MR-2026-0018 are high priority." },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "What date should I record the payment for?" },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "What date should I record the payment for?", ResponseJson = "{\"_wrenHistoryReplyVersion\":2,\"_paymentDraft\":{\"actionType\":\"create-rent-payment\",\"awaiting\":\"date\",\"expiresAtUtc\":\"2099-01-01T00:00:00Z\",\"startedByMessageId\":1}}" },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "Your portfolio has 12 units.", ResponseJson = "{\"_wrenHistoryReplyVersion\":2}" },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "Percy is the tenant on the overdue lease." },
            new WrenMessage { Conversation = conversation, Role = "assistant", Content = "What date should I record the payment for?", ResponseJson = "{\"_paymentDraft\":{\"actionType\":\"create-rent-payment\",\"awaiting\":\"date\",\"expiresAtUtc\":\"2099-01-01T00:00:00Z\",\"startedByMessageId\":1}}" });
        await db.SaveChangesAsync();

        var result = await Service(db, Mock.Of<IOpenAIService>()).GetConversationAsync(OrganizationId, UserId, conversation.Id);

        result.Success.Should().BeTrue();
        result.Data!.Messages.Take(10).Should().OnlyContain(message =>
            message.Content == "This older Wren answer may be incomplete or out of date. Ask the question again for a current answer.");
        result.Data.Messages[10].Content.Should().Be("This older Wren answer may be incomplete or out of date. Ask the question again for a current answer.");
        result.Data.Messages[11].Content.Should().Be("Your portfolio has 12 units.");
        result.Data.Messages[12].Content.Should().Be("Percy is the tenant on the overdue lease.");
        result.Data.Messages[13].Content.Should().Be("What date should I record the payment for?");
    }

    [Fact]
    public async Task ListConversations_KeepsDuplicateDefaultSidebarEntriesInStableMostRecentOrder()
    {
        await using var db = Db();
        SeedAuthority(db);
        var first = new WrenConversation
        {
            OrganizationId = OrganizationId, UserId = UserId, Title = "Rent status",
            UpdatedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)
        };
        var newest = new WrenConversation
        {
            OrganizationId = OrganizationId, UserId = UserId, Title = "  rent   status ",
            UpdatedAt = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc)
        };
        var scoped = new WrenConversation
        {
            OrganizationId = OrganizationId, UserId = UserId, PropertyId = 903, Title = "Rent status",
            UpdatedAt = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc)
        };
        db.WrenConversations.AddRange(first, newest, scoped);
        await db.SaveChangesAsync();
        db.WrenActionConfirmations.Add(new WrenActionConfirmation
        {
            OrganizationId = OrganizationId, UserId = UserId, ConversationId = first.Id,
            ActionType = "create-rent-payment", ActionPayloadJson = "{}", FriendlyLabel = "Record rent payment",
            ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        });
        await db.SaveChangesAsync();

        var service = Service(db, Mock.Of<IOpenAIService>());
        var sidebar = await service.ListConversationsAsync(OrganizationId, UserId);
        var allHistory = await service.ListConversationsAsync(OrganizationId, UserId, includeArchived: true);

        sidebar.Success.Should().BeTrue();
        sidebar.Data!.Select(chat => chat.Id).Should().Equal(scoped.Id, newest.Id, first.Id);
        allHistory.Data!.Select(chat => chat.Id).Should().BeEquivalentTo([first.Id, newest.Id, scoped.Id]);
        (await db.WrenConversations.CountAsync()).Should().Be(3);
    }

    [Fact]
    public async Task ListConversations_DistinguishesSeparateLiveDraftsAndKeepsStableMostRecentOrder()
    {
        await using var db = Db();
        SeedAuthority(db);
        var first = new WrenConversation
        {
            OrganizationId = OrganizationId, UserId = UserId, Title = "Record expense",
            UpdatedAt = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc)
        };
        var second = new WrenConversation
        {
            OrganizationId = OrganizationId, UserId = UserId, Title = "Record expense",
            UpdatedAt = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc)
        };
        db.WrenConversations.AddRange(first, second);
        await db.SaveChangesAsync();
        db.WrenActionConfirmations.AddRange(
            new WrenActionConfirmation
            {
                OrganizationId = OrganizationId, UserId = UserId, ConversationId = first.Id,
                ActionType = "record-expense", ActionPayloadJson = "{}", FriendlyLabel = "Record expense",
                ExpiresAt = DateTime.UtcNow.AddMinutes(10)
            },
            new WrenActionConfirmation
            {
                OrganizationId = OrganizationId, UserId = UserId, ConversationId = second.Id,
                ActionType = "record-expense", ActionPayloadJson = "{}", FriendlyLabel = "Record expense",
                ExpiresAt = DateTime.UtcNow.AddMinutes(10)
            });
        await db.SaveChangesAsync();

        var sidebar = await Service(db, Mock.Of<IOpenAIService>()).ListConversationsAsync(OrganizationId, UserId);

        sidebar.Data!.Select(chat => chat.Id).Should().Equal(second.Id, first.Id);
        sidebar.Data.Select(chat => chat.Title).Should().OnlyHaveUniqueItems();
        sidebar.Data.Select(chat => chat.Title).Should().Equal($"Record expense · chat {second.Id}", $"Record expense · chat {first.Id}");
        foreach (var confirmation in db.WrenActionConfirmations) confirmation.Status = "declined";
        await db.SaveChangesAsync();
        var afterDismissal = await Service(db, Mock.Of<IOpenAIService>()).ListConversationsAsync(OrganizationId, UserId);
        afterDismissal.Data!.Select(chat => chat.Title).Should().Equal(sidebar.Data.Select(chat => chat.Title));
    }

    [Fact]
    public async Task ListConversations_DistinguishesCompletedChatsWithTheSameTitleInDifferentScopes()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 903, OrganizationId = OrganizationId, Name = "Maple House" },
            new Property { Id = 904, OrganizationId = OrganizationId, Name = "Willow House" });
        var first = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, PropertyId = 903, Title = "Record expense" };
        var second = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, PropertyId = 904, Title = "Record expense" };
        db.WrenConversations.AddRange(first, second);
        await db.SaveChangesAsync();

        var sidebar = await Service(db, Mock.Of<IOpenAIService>()).ListConversationsAsync(OrganizationId, UserId);

        sidebar.Data!.Select(chat => chat.Title).Should().BeEquivalentTo(
            [$"Record expense · chat {first.Id}", $"Record expense · chat {second.Id}"]);
    }

    [Fact]
    public async Task ListConversations_NormalizesOldTitlesAndKeepsDistinctPropertyDetails()
    {
        await using var db = Db();
        SeedAuthority(db);
        db.Properties.AddRange(
            new Property { Id = 903, OrganizationId = OrganizationId, Name = "Maple House" },
            new Property { Id = 904, OrganizationId = OrganizationId, Name = "Willow House" });
        var overview = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Property portfolio overview", UpdatedAt = DateTime.UtcNow.AddDays(-1) };
        var summary = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Portfolio summary", UpdatedAt = DateTime.UtcNow };
        var expense = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Record an expense of $50 for [PERSON]" };
        var maple = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, PropertyId = 903, Title = "Property details" };
        var willow = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, PropertyId = 904, Title = "Property details" };
        var legacyDetails = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Property details" };
        var renewal = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Lease renewal" };
        var expirations = new WrenConversation { OrganizationId = OrganizationId, UserId = UserId, Title = "Upcoming lease renewals" };
        db.WrenConversations.AddRange(overview, summary, expense, maple, willow, legacyDetails, renewal, expirations);
        await db.SaveChangesAsync();
        var service = Service(db, Mock.Of<IOpenAIService>());

        var sidebar = await service.ListConversationsAsync(OrganizationId, UserId);
        sidebar.Data!.Select(chat => chat.Title).Should().BeEquivalentTo(
            [$"Portfolio summary · chat {summary.Id}", $"Portfolio summary · chat {overview.Id}",
                $"Record expense · chat {expense.Id}", $"Property details · Maple House · chat {maple.Id}",
                $"Property details · Willow House · chat {willow.Id}", $"Property details · previous context · chat {legacyDetails.Id}",
                $"Lease renewal request · chat {renewal.Id}", $"Upcoming lease expirations · chat {expirations.Id}"]);
        var history = await service.GetConversationAsync(OrganizationId, UserId, expense.Id);
        history.Data!.Title.Should().Be("Record expense");
        (await db.WrenConversations.CountAsync()).Should().Be(8);
    }

    [Fact]
    public async Task ListConversations_DismissedDraftKeepsPriorConversationVisible()
    {
        await using var db = Db();
        SeedAuthority(db);
        var abandoned = new WrenConversation
        {
            OrganizationId = OrganizationId, UserId = UserId, Title = "Rent payment",
            UpdatedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)
        };
        var dismissed = new WrenConversation
        {
            OrganizationId = OrganizationId, UserId = UserId, Title = " rent  payment ",
            UpdatedAt = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc)
        };
        db.WrenConversations.AddRange(abandoned, dismissed);
        db.WrenMessages.AddRange(
            new WrenMessage
            {
                Conversation = abandoned, Role = "assistant", Content = "What date should I record the payment for?",
                ResponseJson = "{\"_paymentDraft\":{\"actionType\":\"create-rent-payment\",\"awaiting\":\"date\",\"expiresAtUtc\":\"2026-11-01T00:00:00Z\",\"startedByMessageId\":1}}"
            },
            new WrenMessage { Conversation = dismissed, Role = "assistant", Content = "Okay, I discarded that draft." });
        await db.SaveChangesAsync();

        var sidebar = await Service(db, Mock.Of<IOpenAIService>()).ListConversationsAsync(OrganizationId, UserId);
        var allHistory = await Service(db, Mock.Of<IOpenAIService>()).ListConversationsAsync(OrganizationId, UserId, includeArchived: true);

        sidebar.Success.Should().BeTrue();
        sidebar.Data!.Select(chat => chat.Id).Should().Equal(dismissed.Id, abandoned.Id);
        allHistory.Data!.Select(chat => chat.Id).Should().BeEquivalentTo([abandoned.Id, dismissed.Id]);
        (await db.WrenConversations.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task ListConversations_ReturnsEveryGeneralChatBeyondTheFormerSidebarCap()
    {
        await using var db = Db();
        SeedAuthority(db);
        var oldest = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var conversations = Enumerable.Range(0, 101).Select(index => new WrenConversation
        {
            OrganizationId = OrganizationId,
            UserId = UserId,
            Title = "Quick question",
            UpdatedAt = oldest.AddMinutes(index)
        }).ToArray();
        db.WrenConversations.AddRange(conversations);
        await db.SaveChangesAsync();

        var sidebar = await Service(db, Mock.Of<IOpenAIService>()).ListConversationsAsync(OrganizationId, UserId);

        sidebar.Success.Should().BeTrue();
        sidebar.Data!.Should().HaveCount(101);
        sidebar.Data.Select(chat => chat.Id).Should().Equal(conversations.Reverse().Select(chat => chat.Id));
        sidebar.Data.Select(chat => chat.Title).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Chat_PersistsAssistantResponseAndCompletedReceiptTogether()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Model().Object);

        var result = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "atomic-response-001", Message = "Describe my rental unit layouts" });

        result.Success.Should().BeTrue();
        var assistant = await db.WrenMessages.AsNoTracking().SingleAsync(x => x.Role == "assistant");
        assistant.Content.Should().Be(result.Data!.Content);
        assistant.ResponseJson.Should().Contain("Portfolio");
        (await db.WrenChatOperations.AsNoTracking().SingleAsync()).CompletedResponseJson.Should().Be(assistant.ResponseJson);
    }

    [Fact]
    public async Task Chat_WritesRedactedStartedCompletedAndReplayAuditLifecycle()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Model().Object);
        const string secret = "Ada Tenant at 499 Private Road";
        var request = new WrenChatRequestDto { ClientRequestId = "audit-lifecycle-001", Message = secret };

        (await service.ChatAsync(OrganizationId, UserId, request)).Success.Should().BeTrue();
        (await service.ChatAsync(OrganizationId, UserId, request)).Success.Should().BeTrue();

        (await db.WrenChatOperations.AsNoTracking().SingleAsync()).Status.Should().Be("completed");
        var audits = await db.WrenAuditRecords.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        audits.Select(x => x.EventType).Should().Equal("chat_started", "chat_completed", "chat_replay");
        audits.Should().OnlyContain(x => x.OrganizationId == OrganizationId && x.UserId == UserId &&
            !x.Detail.Contains("Ada") && !x.Detail.Contains("Private Road") && !x.EventKey.Contains(secret));
    }

    [Fact]
    public async Task Chat_EarlyConversationRejection_TerminalizesOperationAndAuditsRejection()
    {
        await using var db = Db();
        SeedAuthority(db);
        var service = Service(db, Model().Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "missing-conversation-001", ConversationId = 884422, Message = "portfolio"
        });

        result.StatusCode.Should().Be(404);
        (await db.WrenChatOperations.AsNoTracking().SingleAsync()).Status.Should().Be("rejected");
        (await db.WrenAuditRecords.AsNoTracking().Select(x => x.EventType).ToListAsync())
            .Should().Equal("chat_started", "chat_rejected");
    }

    [Fact]
    public async Task Chat_Exception_TerminalizesOperationAndWritesGenericFailureAudit()
    {
        await using var db = Db();
        SeedAuthority(db);
        var model = Model();
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ThrowsAsync(new InvalidOperationException("Ada Tenant secret failure"));
        var service = Service(db, model.Object);

        var result = await service.ChatAsync(OrganizationId, UserId, new()
        {
            ClientRequestId = "failed-chat-001", Message = "portfolio"
        });

        result.StatusCode.Should().Be(500);
        (await db.WrenChatOperations.AsNoTracking().SingleAsync()).Status.Should().Be("failed");
        var audits = await db.WrenAuditRecords.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        audits.Select(x => x.EventType).Should().Equal("chat_started", "chat_failed");
        audits.Should().OnlyContain(x => !x.Detail.Contains("Ada") && !x.Detail.Contains("secret"));
    }

    [Fact]
    public async Task PropertyChat_PersistsAssociation_AndArchivesOnlyForItsOwner()
    {
        await using var db = Db();
        SeedAuthority(db);
        const long propertyId = 903;
        db.Properties.Add(new Property { Id = propertyId, OrganizationId = OrganizationId, LandlordId = UserId });
        await db.SaveChangesAsync();
        var service = Service(db, Model().Object);

        var created = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "property-chat-create", Message = "Describe my rental unit layouts", PropertyId = propertyId });
        created.Success.Should().BeTrue();
        var id = created.Data!.ConversationId;

        var otherProperty = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "property-chat-create", Message = "Describe my rental unit layouts", PropertyId = propertyId + 1 });
        otherProperty.StatusCode.Should().Be(409);

        var continued = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "property-chat-continue", Message = "Describe my rental unit layouts", ConversationId = id });
        continued.Success.Should().BeTrue();
        (await service.ListConversationsAsync(OrganizationId, UserId)).Data.Should()
            .ContainSingle(chat => chat.Id == id && chat.PropertyId == propertyId);
        (await service.GetConversationAsync(OrganizationId, UserId, id)).Data!.PropertyId.Should().Be(propertyId);
        (await service.ArchiveConversationAsync(OrganizationId, UserId + 1, id)).StatusCode.Should().Be(404);
        (await service.ArchiveConversationAsync(OrganizationId, UserId, id)).Success.Should().BeTrue();
        (await service.ListConversationsAsync(OrganizationId, UserId)).Data.Should().BeEmpty();
        (await service.GetConversationAsync(OrganizationId, UserId, id)).Data!.Messages.Should().HaveCount(4);
    }

    [Fact]
    public async Task PropertyChat_RejectsPropertyOutsideCurrentOrganization()
    {
        await using var db = Db();
        SeedAuthority(db);
        const long propertyId = 903;
        db.Properties.Add(new Property { Id = propertyId, OrganizationId = OrganizationId + 1, LandlordId = UserId });
        await db.SaveChangesAsync();
        var service = Service(db, Mock.Of<IOpenAIService>());

        var result = await service.ChatAsync(OrganizationId, UserId,
            new() { ClientRequestId = "property-chat-forbidden", Message = "Describe my rental unit layouts", PropertyId = propertyId });

        result.StatusCode.Should().Be(404);
        db.WrenConversations.Should().BeEmpty();
    }

    private static Mock<IOpenAIService> Model()
    {
        var model = new Mock<IOpenAIService>(MockBehavior.Strict);
        model.Setup(x => x.GenerateJsonAsync<AICopilotService.WrenReadPlan>(It.IsAny<string>(), 300))
            .ReturnsAsync(ServiceResponse<AICopilotService.WrenReadPlan>.CreateSuccess(new() { Scopes = [] }));
        model.Setup(x => x.GenerateJsonAsync<WrenChatResponseDto>(It.IsAny<string>(), 1800))
            .ReturnsAsync(ServiceResponse<WrenChatResponseDto>.CreateSuccess(new()
            {
                Content = "Portfolio answer", ActivityLabel = "Portfolio", ConversationTitle = "Portfolio overview"
            }));
        return model;
    }

    private static void SeedAuthority(DataContext db)
    {
        db.Organizations.Add(new Organization { Id = OrganizationId, Name = "Org", IsActive = true });
        db.Users.Add(new User { Id = UserId, FirstName = "Wren", Email = "idempotency@example.test" });
        db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = OrganizationId, UserId = UserId, Role = "Manager", IsActive = true
        });
        db.SaveChanges();
    }

    private static DataContext Db() => new(new DbContextOptionsBuilder<DataContext>()
        .UseInMemoryDatabase($"wren-idempotency-{Guid.NewGuid()}", options => options.EnableNullChecks(false)).Options);

    private static AICopilotService Service(DataContext db, IOpenAIService model, IRentCollectionService? rentCollection = null)
    {
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(x => x.GetPropertiesByOrganizationId(OrganizationId))
            .ReturnsAsync(new List<brownstone_hub_api.Dtos.Property.LoadPropertyDto>());
        return new(
            properties.Object, Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(),
            Mock.Of<IPaymentRepository>(), Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(),
            Mock.Of<IChecklistRepository>(), Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(),
            Mock.Of<IUserRepository>(), db, model, NullLogger<AICopilotService>.Instance,
            rentCollection ?? Mock.Of<IRentCollectionService>(MockBehavior.Strict));
    }
}
