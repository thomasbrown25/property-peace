using System.Text.Json;
using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Dtos.Maintenance;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.AICopilotService;
using brownstone_hub_api.Services.Maintenance;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenMaintenanceMutationTests
{
    private const long OrganizationId = 101;
    private const long UserId = 201;
    private const long RequestId = 501;
    private const long OtherRequestId = 502;
    private const long ForeignRequestId = 503;
    private const string RequestRoute = "/landlord/maintenance/501";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("Can you set this maintenance request to in progress?", RequestId, EMaintenanceStatus.InProgress)]
    [InlineData("Mark maintenance request #501 as in progress.", OtherRequestId, EMaintenanceStatus.InProgress)]
    [InlineData("Update MR-2026-0011 to in progress.", OtherRequestId, EMaintenanceStatus.InProgress)]
    [InlineData("Okay, I found it. Can you just set the status to complete for me?", RequestId, EMaintenanceStatus.Resolved)]
    public async Task StatusChange_PreviewsScopedRequest_AndCallsExistingWorkflowOnce(string message, long pageRequestId, EMaintenanceStatus newStatus)
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);
        var command = new ChangeMaintenanceStatusDto(newStatus, EMaintenanceStatus.Reported);
        maintenance.Setup(api => api.ChangeStatusAsync(RequestId, command,
            It.IsAny<CancellationToken>())).Returns(async (long id, ChangeMaintenanceStatusDto draft, CancellationToken cancellationToken) =>
        {
            var status = draft.Status.ToString();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE MaintenanceRequests SET Status = {status}, RowVersion = X'0203' WHERE Id = {id}", cancellationToken);
            var json = JsonSerializer.Serialize(new { Id = id, PropertyId = 301, UnitId = 401, draft.Status }, WebJson);
            return MaintenanceApiResult<MaintenanceRequestDetailDto>.Success(JsonSerializer.Deserialize<MaintenanceRequestDetailDto>(json, WebJson)!);
        });
        var service = WrenMaintenanceConfirmationTests.Service(db, maintenance.Object);

        var preview = await ChatAsync(service, message, pageRequestId);

        Assert.NotNull(preview.PendingConfirmation);
        Assert.Contains(preview.Items, item => item.Title == "Property" && item.Detail == "Shannon House");
        Assert.Contains(preview.Items, item => item.Title == "New status" && item.Detail == (newStatus == EMaintenanceStatus.InProgress ? "In progress" : "Resolved"));
        Assert.Equal(EMaintenanceStatus.Reported, await db.MaintenanceRequests.Where(request => request.Id == RequestId).Select(request => request.Status).SingleAsync());
        maintenance.VerifyNoOtherCalls();

        var confirmed = await service.ConfirmActionAsync(OrganizationId, UserId, preview.PendingConfirmation.Id);
        var replay = await service.ConfirmActionAsync(OrganizationId, UserId, preview.PendingConfirmation.Id);
        Assert.Equal("completed", confirmed.Data!.Status);
        Assert.Equal(RequestRoute, confirmed.Data.ResultRoute);
        Assert.Equal(RequestRoute, replay.Data!.ResultRoute);
        Assert.Equal(1, await db.MaintenanceCommandReceipts.CountAsync());
        Assert.Equal(newStatus, await db.MaintenanceRequests.Where(request => request.Id == RequestId).Select(request => request.Status).SingleAsync());
        maintenance.Verify(api => api.ChangeStatusAsync(RequestId, command,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompleteIssueWithoutContext_AsksWhichRequest_ThenPreviewsTheChange()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);
        var service = WrenMaintenanceConfirmationTests.Service(db, maintenance.Object);

        var question = await ChatAsync(service, "This issue is already complete. Let’s go ahead and set this status to complete.", null);

        Assert.Contains("Which maintenance request should I change?", question.Content);
        Assert.Null(question.PendingConfirmation);
        Assert.Empty(await db.WrenActionConfirmations.ToListAsync());

        var preview = await ChatAsync(service, "Request #501", null, question.ConversationId);

        Assert.NotNull(preview.PendingConfirmation);
        Assert.Contains(preview.Items, item => item.Title == "Request" && item.Detail.Contains("Leaking sink"));
        Assert.Contains(preview.Items, item => item.Title == "New status" && item.Detail == "Resolved");
        Assert.Equal(EMaintenanceStatus.Reported, await db.MaintenanceRequests.Where(request => request.Id == RequestId)
            .Select(request => request.Status).SingleAsync());
        maintenance.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CloseThatTicket_UsesTheExactCurrentTicketAndPreviewsBeforeChangingIt()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);
        var service = WrenMaintenanceConfirmationTests.Service(db, maintenance.Object);

        var preview = await ChatAsync(service, "Close that ticket.", RequestId);

        Assert.NotNull(preview.PendingConfirmation);
        Assert.Equal("Update maintenance status", preview.PendingConfirmation.ActionLabel);
        Assert.Contains(preview.Items, item => item.Title == "Request" && item.Detail.Contains("MR-2026-0011"));
        Assert.Contains(preview.Items, item => item.Title == "New status" && item.Detail == "Resolved");
        Assert.Equal(EMaintenanceStatus.Reported, await db.MaintenanceRequests.Where(request => request.Id == RequestId)
            .Select(request => request.Status).SingleAsync());
        maintenance.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EditAndDelete_PreviewTheSpecificRequest_AndDecliningLeavesItUnchanged()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);
        var service = WrenMaintenanceConfirmationTests.Service(db, maintenance.Object);

        var edit = await ChatAsync(service, "Change the title of maintenance request #501 to Kitchen sink leaking.", OtherRequestId);
        Assert.Equal("Edit maintenance request", edit.PendingConfirmation?.ActionLabel);
        Assert.Contains(edit.Items, item => item.Title == "New title" && item.Detail == "Kitchen sink leaking");
        var declined = await service.DeclineConfirmationAsync(OrganizationId, UserId, edit.PendingConfirmation!.Id);
        Assert.Equal("declined", declined.Data!.Status);

        var delete = await ChatAsync(service, "Delete maintenance request #501.", OtherRequestId);
        Assert.Equal("Delete maintenance request", delete.PendingConfirmation?.ActionLabel);
        Assert.Contains(delete.Items, item => item.Detail.Contains("MR-2026-0011"));
        Assert.Null((await ChatAsync(service, "Delete maintenance request #503.", RequestId)).PendingConfirmation);
        Assert.Equal("Leaking sink", await db.MaintenanceRequests.Where(request => request.Id == RequestId).Select(request => request.Title).SingleAsync());
        maintenance.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EditAndDelete_ConfirmAgainstTheScopedCurrentVersion_AndRetainTheRemovedRecord()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var service = WrenMaintenanceConfirmationTests.Service(db, new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict).Object);

        var edit = await ChatAsync(service, "Change the title of maintenance request #501 to Kitchen sink leaking.", OtherRequestId);
        Assert.NotNull(edit.PendingConfirmation);
        var edited = await service.ConfirmActionAsync(OrganizationId, UserId, edit.PendingConfirmation!.Id);
        Assert.Equal("completed", edited.Data!.Status);
        Assert.Equal("Kitchen sink leaking", await db.MaintenanceRequests.Where(request => request.Id == RequestId)
            .Select(request => request.Title).SingleAsync());

        var deletion = await ChatAsync(service, "Delete maintenance request #501.", OtherRequestId, edit.ConversationId);
        Assert.NotNull(deletion.PendingConfirmation);
        var deleted = await service.ConfirmActionAsync(OrganizationId, UserId, deletion.PendingConfirmation!.Id);
        Assert.Equal("completed", deleted.Data!.Status);
        Assert.False(await db.MaintenanceRequests.AnyAsync(request => request.Id == RequestId));
        Assert.True(await db.MaintenanceRequests.IgnoreQueryFilters().AnyAsync(request => request.Id == RequestId && request.DeletedAtUtc != null));
    }

    [Fact]
    public async Task Delete_RejectsActiveRequests_BeforePreviewAndAgainAtConfirmation()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var service = WrenMaintenanceConfirmationTests.Service(db, new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict).Object);

        await db.Database.ExecuteSqlRawAsync("UPDATE MaintenanceRequests SET Status = 'InProgress' WHERE Id = 501");
        var active = await ChatAsync(service, "Delete maintenance request #501.", OtherRequestId);
        Assert.Null(active.PendingConfirmation);
        Assert.Contains("active", active.Content, StringComparison.OrdinalIgnoreCase);

        await db.Database.ExecuteSqlRawAsync("UPDATE MaintenanceRequests SET Status = 'Reported' WHERE Id = 501");
        var preview = await ChatAsync(service, "Delete maintenance request #501.", OtherRequestId);
        Assert.NotNull(preview.PendingConfirmation);
        await db.Database.ExecuteSqlRawAsync("UPDATE MaintenanceRequests SET Status = 'InProgress' WHERE Id = 501");

        var confirmed = await service.ConfirmActionAsync(OrganizationId, UserId, preview.PendingConfirmation!.Id);
        Assert.Equal("failed", confirmed.Data!.Status);
        Assert.Contains("active", confirmed.Data.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(await db.MaintenanceRequests.AnyAsync(request => request.Id == RequestId));
    }

    [Fact]
    public async Task Edit_PreviewDoesNotAddUserProvidedTextToVoiceDisplayValues()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var service = WrenMaintenanceConfirmationTests.Service(db, new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict).Object);
        const string description = "Tenant access note: call 555-555-0199";

        var preview = await ChatAsync(service,
            $"Change the description of maintenance request #501 to {description}.", OtherRequestId);

        Assert.NotNull(preview.PendingConfirmation);
        Assert.DoesNotContain(description, preview.VoiceDisplayValues ?? []);
    }

    [Fact]
    public async Task VendorAssignment_FollowsUpOnMissingVendor_AndKeepsTheOriginalRequest()
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);
        var command = new AssignMaintenanceCommandDto(EAssignedToType.Vendor, 701, 601, false);
        maintenance.Setup(api => api.AssignAsync(RequestId, command, It.IsAny<CancellationToken>()))
            .Returns(async (long id, AssignMaintenanceCommandDto assignment, CancellationToken cancellationToken) =>
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE MaintenanceRequests SET Status = 'Assigned', VendorId = {assignment.VendorId} WHERE Id = {id}", cancellationToken);
                return MaintenanceApiResult<MaintenanceAssignmentDto>.Success(new(EAssignedToType.Vendor, 701, 601, false, UserId, DateTimeOffset.UtcNow));
            });
        var service = WrenMaintenanceConfirmationTests.Service(db, maintenance.Object);

        var question = await ChatAsync(service, "Assign this maintenance request.", RequestId);
        Assert.Contains("Which vendor", question.Content);
        Assert.Null(question.PendingConfirmation);
        var preview = await ChatAsync(service, "Delta Plumbing", OtherRequestId, question.ConversationId);
        Assert.NotNull(preview.PendingConfirmation);
        Assert.Contains(preview.Items, item => item.Title == "Vendor" && item.Detail == "Delta Plumbing");
        Assert.Contains(preview.Items, item => item.Title == "Property" && item.Detail == "Shannon House");
        maintenance.VerifyNoOtherCalls();

        var result = await service.ConfirmActionAsync(OrganizationId, UserId, preview.PendingConfirmation.Id);
        var reopened = await service.GetConversationAsync(OrganizationId, UserId, preview.ConversationId);
        Assert.Equal("completed", result.Data!.Status);
        Assert.Equal(RequestRoute, result.Data.ResultRoute);
        Assert.Equal(RequestRoute, reopened.Data!.Messages.Last().PendingConfirmation?.ResultRoute);
        maintenance.Verify(api => api.AssignAsync(RequestId, command, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("Resolve request #503.")]
    [InlineData("Cancel the appointment for maintenance request #501.")]
    [InlineData("Cancel lease #501.")]
    [InlineData("Cancel request #501 and assign it to Delta Plumbing.")]
    [InlineData("Resolve request #501. Can you just assign request #502 to Delta Plumbing?")]
    [InlineData("Mark requests #501 and #502 resolved.")]
    [InlineData("Assign this maintenance request to Out of town Plumbing.")]
    [InlineData("Assign this maintenance request to Unlinked Plumbing.")]
    [InlineData("Assign this maintenance request to Swift Plumbing.")]
    [InlineData("Mark this maintenance request as assigned.")]
    public async Task Draft_AmbiguousUnrelatedOrUnavailableTargets_DoNotOfferConfirmation(string message)
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);
        var service = WrenMaintenanceConfirmationTests.Service(db, maintenance.Object);

        var response = await ChatAsync(service, message, RequestId);

        Assert.Null(response.PendingConfirmation);
        Assert.Empty(await db.WrenActionConfirmations.ToListAsync());
        Assert.Empty(await db.MaintenanceCommandReceipts.ToListAsync());
        maintenance.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false, "failed")]
    [InlineData(true, "denied")]
    public async Task Confirmation_RejectsConcurrentChangesOrPermissionRevocation(bool revokePermission, string expected)
    {
        await using var database = await CreateDatabaseAsync();
        await using var db = database.Context();
        var maintenance = new Mock<IMaintenanceRequestApiService>(MockBehavior.Strict);
        var service = WrenMaintenanceConfirmationTests.Service(db, maintenance.Object);
        var preview = await ChatAsync(service, "Mark this request resolved.", RequestId);
        Assert.NotNull(preview.PendingConfirmation);

        if (revokePermission)
            await db.Database.ExecuteSqlRawAsync("UPDATE OrganizationMembers SET CanManageMaintenance = 0 WHERE OrganizationId = 101 AND UserId = 201");
        else
            await db.Database.ExecuteSqlRawAsync("UPDATE MaintenanceRequests SET RowVersion = X'0304' WHERE Id = 501");

        var result = await service.ConfirmActionAsync(OrganizationId, UserId, preview.PendingConfirmation.Id);

        Assert.Equal(expected, result.Data!.Status);
        Assert.Null(result.Data.ResultRoute);
        Assert.Equal(0, await db.MaintenanceCommandReceipts.CountAsync());
        maintenance.VerifyNoOtherCalls();
    }

    private static async Task<WrenChatResponseDto> ChatAsync(AICopilotService service, string message, long? pageRequestId, long? conversationId = null)
    {
        var result = await service.ChatAsync(OrganizationId, UserId, new WrenChatRequestDto
        {
            ClientRequestId = $"maintenance-mutation-{Guid.NewGuid():N}", ConversationId = conversationId,
            ContextMaintenanceRequestId = pageRequestId, Message = message
        });
        Assert.True(result.Success, result.Message);
        return Assert.IsType<WrenChatResponseDto>(result.Data);
    }

    private static async Task<WrenChatRelationalAdversarialTests.RelationalDatabase> CreateDatabaseAsync()
    {
        var database = await WrenMaintenanceConfirmationTests.CreateDatabaseAsync();
        await using var db = database.Context();
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE Users ADD COLUMN FirstName TEXT;
            ALTER TABLE Users ADD COLUMN LastName TEXT;
            INSERT INTO MaintenanceRequests (Id, OrganizationId, PropertyId, UnitId, Title, OrderNumber)
                VALUES (501, 101, 301, 401, 'Leaking sink', 'MR-2026-0011'), (502, 101, 303, 402, 'Broken door', 'MR-2026-0012'),
                       (503, 102, 302, NULL, 'Foreign request', 'MR-2026-0020');
            CREATE TABLE Vendors (Id INTEGER PRIMARY KEY, OrganizationId INTEGER, Name TEXT NOT NULL, BusinessName TEXT,
                PortalUserId INTEGER, IsActive INTEGER NOT NULL, IsDeleted INTEGER NOT NULL);
            INSERT INTO Vendors VALUES (601, 101, 'Delta', 'Delta Plumbing', 701, 1, 0), (602, 102, 'Out of town Plumbing', NULL, 702, 1, 0),
                (603, 101, 'Unlinked Plumbing', NULL, NULL, 1, 0), (604, 101, 'Swift Plumbing', 'Swift Plumbing North', 704, 1, 0),
                (605, 101, 'Swift Plumbing', 'Swift Plumbing West', 705, 1, 0);
            """);
        return database;
    }
}
