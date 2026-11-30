using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.LeaseTransitionChecklist;
using brownstone_hub_api.Dtos.User;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.Checklists;
using brownstone_hub_api.Repositories.Users;
using brownstone_hub_api.Services.EmailService;
using brownstone_hub_api.Services.LeaseTransitionChecklistService;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.Checklists;

public sealed class LeaseTransitionChecklistServiceTests
{
    [Fact]
    public async Task Create_FromLease_InheritsTheLeaseUnit_AndReusesTheRequest()
    {
        await using var db = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Properties.Add(new Property { Id = 3, Name = "Maple House", LandlordId = 42, OrganizationId = 7, PropertyType = EPropertyType.MultiUnit });
        db.Units.Add(new Unit { Id = 12, Name = "Unit 2", PropertyId = 3, OrganizationId = 7 });
        db.Leases.Add(new Lease { Id = 19, UnitId = 12, OrganizationId = 7 });
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var request = new CreateLeaseTransitionChecklistDto { PropertyId = 3, LeaseId = 19, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "transition-retry-1" };

        var first = await service.Create(request);
        var retry = await service.Create(new CreateLeaseTransitionChecklistDto { PropertyId = 3, LeaseId = 19, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "transition-retry-1" });

        first.Success.Should().BeTrue();
        first.Data!.UnitId.Should().Be(12);
        first.Data.Items.Select(x => x.Key).Should().Equal("confirm-handoff", "unit-ready", "condition-report", "access-devices", "share-records");
        first.Data.Items.Should().Contain(x => x.Key == "condition-report" && !x.AllowNotApplicable);
        retry.Success.Should().BeTrue();
        retry.Data!.Id.Should().Be(first.Data.Id);
        (await db.LeaseTransitionChecklists.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task LinkConditionReport_AllowsPropertyLevelLegacyReportForTheOnlyUnit()
    {
        await using var db = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Properties.Add(new Property { Id = 3, LandlordId = 42, OrganizationId = 7, PropertyType = EPropertyType.SingleFamily });
        db.Units.Add(new Unit { Id = 12, PropertyId = 3, OrganizationId = 7 });
        db.LeaseTransitionChecklists.Add(new LeaseTransitionChecklist { Id = 90, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "handoff-1", Items = [new LeaseTransitionChecklistItem { Key = "condition-report", Label = "Complete condition report" }] });
        db.Checklists.Add(new Checklist { Id = 44, OrganizationId = 7, LandlordId = 42, PropertyId = 3, ChecklistType = ETenantDocumentType.MoveInChecklist });
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var response = await service.LinkConditionReport(90, new LinkConditionReportDto { ConditionReportId = 44 });

        response.Success.Should().BeTrue();
        response.Data!.ConditionReportId.Should().Be(44);
    }

    [Fact]
    public async Task LinkToLease_PreservesExistingChecklistItemsAndConditionReport()
    {
        await using var db = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Properties.Add(new Property { Id = 3, LandlordId = 42, OrganizationId = 7, PropertyType = EPropertyType.SingleFamily });
        db.Units.Add(new Unit { Id = 12, PropertyId = 3, OrganizationId = 7 });
        db.Leases.Add(new Lease { Id = 19, UnitId = 12, OrganizationId = 7 });
        db.Checklists.Add(new Checklist { Id = 44, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12, ChecklistType = ETenantDocumentType.ConditionReport, IsCompleted = true });
        db.LeaseTransitionChecklists.Add(new LeaseTransitionChecklist
        {
            Id = 90, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12,
            Phase = ELeaseTransitionPhase.MoveIn, RequestId = "pre-lease-handoff", ConditionReportId = 44,
            Items = [new LeaseTransitionChecklistItem { Key = "unit-ready", Label = "Ready", Status = ELeaseTransitionItemStatus.Done, CompletedAt = DateTime.UtcNow }, new LeaseTransitionChecklistItem { Key = "condition-report", Label = "Complete condition report" }]
        });
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var response = await service.LinkToLease(90, new LinkLeaseTransitionChecklistDto { LeaseId = 19 });
        var retry = await service.LinkToLease(90, new LinkLeaseTransitionChecklistDto { LeaseId = 19 });

        response.Success.Should().BeTrue();
        response.Data!.LeaseId.Should().Be(19);
        response.Data.ConditionReportId.Should().Be(44);
        response.Data.Items.Should().Contain(x => x.Key == "unit-ready" && x.Status == ELeaseTransitionItemStatus.Done);
        response.Data.Items.Should().Contain(x => x.Key == "condition-report" && x.Status == ELeaseTransitionItemStatus.Done);
        retry.Success.Should().BeTrue();
        retry.Data!.Id.Should().Be(90);
        (await db.LeaseTransitionChecklists.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task GetLinkable_ReturnsOnlyUnlinkedChecklistForTheLeaseUnitAndPhase()
    {
        await using var db = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Properties.Add(new Property { Id = 3, LandlordId = 42, OrganizationId = 7, PropertyType = EPropertyType.MultiUnit });
        db.Units.AddRange(new Unit { Id = 12, PropertyId = 3, OrganizationId = 7 }, new Unit { Id = 13, PropertyId = 3, OrganizationId = 7 });
        db.Leases.Add(new Lease { Id = 19, UnitId = 12, OrganizationId = 7 });
        db.LeaseTransitionChecklists.AddRange(
            new LeaseTransitionChecklist { Id = 90, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "match", Items = [] },
            new LeaseTransitionChecklist { Id = 91, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 13, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "wrong-unit", Items = [] },
            new LeaseTransitionChecklist { Id = 92, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12, Phase = ELeaseTransitionPhase.MoveOut, RequestId = "wrong-phase", Items = [] });
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var response = await service.ListLinkable(19, ELeaseTransitionPhase.MoveIn);

        response.Success.Should().BeTrue();
        response.Data!.Select(x => x.Id).Should().Equal(90);
    }

    [Fact]
    public async Task LinkToLease_RejectsAnExistingChecklistForTheSameLeasePhase()
    {
        await using var db = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Properties.Add(new Property { Id = 3, LandlordId = 42, OrganizationId = 7, PropertyType = EPropertyType.SingleFamily });
        db.Units.Add(new Unit { Id = 12, PropertyId = 3, OrganizationId = 7 });
        db.Leases.Add(new Lease { Id = 19, UnitId = 12, OrganizationId = 7 });
        db.LeaseTransitionChecklists.AddRange(
            new LeaseTransitionChecklist { Id = 90, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "pre-lease", Items = [] },
            new LeaseTransitionChecklist { Id = 91, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12, LeaseId = 19, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "existing", Items = [] });
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var response = await service.LinkToLease(90, new LinkLeaseTransitionChecklistDto { LeaseId = 19 });

        response.Success.Should().BeFalse();
        response.StatusCode.Should().Be(409);
        (await db.LeaseTransitionChecklists.FindAsync(90L))!.LeaseId.Should().BeNull();
    }

    [Fact]
    public async Task LinkToLease_RejectsChecklistWhoseConditionReportBelongsToAnotherLease()
    {
        await using var db = new DataContext(new DbContextOptionsBuilder<DataContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Properties.Add(new Property { Id = 3, LandlordId = 42, OrganizationId = 7, PropertyType = EPropertyType.SingleFamily });
        db.Units.Add(new Unit { Id = 12, PropertyId = 3, OrganizationId = 7 });
        db.Leases.AddRange(new Lease { Id = 19, UnitId = 12, OrganizationId = 7 }, new Lease { Id = 20, UnitId = 12, OrganizationId = 7 });
        db.Checklists.Add(new Checklist { Id = 44, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12, LeaseId = 20, ChecklistType = ETenantDocumentType.ConditionReport });
        db.LeaseTransitionChecklists.Add(new LeaseTransitionChecklist { Id = 90, OrganizationId = 7, LandlordId = 42, PropertyId = 3, UnitId = 12, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "pre-lease", ConditionReportId = 44, Items = [] });
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var link = await service.LinkToLease(90, new LinkLeaseTransitionChecklistDto { LeaseId = 19 });
        var linkable = await service.ListLinkable(19, ELeaseTransitionPhase.MoveIn);

        link.Success.Should().BeFalse();
        link.StatusCode.Should().Be(400);
        linkable.Success.Should().BeTrue();
        linkable.Data.Should().BeEmpty();
    }

    [Fact]
    public async Task SchedulingPickup_PersistsTimeZoneAndCompletesOnlyTheScheduleTask()
    {
        await using var db = await CreateMoveInRental();
        var service = CreateService(db);
        var checklist = await CreateMoveInChecklist(service);

        var saved = await service.SaveHandoffSchedule(checklist.Id, PickupSchedule());
        var reloaded = await service.Get(checklist.Id);

        saved.Success.Should().BeTrue();
        reloaded.Data!.HandoffSchedule!.PickupAt.Should().Be(new DateTimeOffset(2026, 12, 1, 20, 30, 0, TimeSpan.Zero));
        reloaded.Data.HandoffSchedule.PickupLocalDateTime.Should().Be("2026-12-01T15:30");
        reloaded.Data.HandoffSchedule.Location.Should().Be("Building lobby");
        reloaded.Data.Items.Single(x => x.Key == "confirm-handoff").Status.Should().Be(ELeaseTransitionItemStatus.Done);
        reloaded.Data.Items.Single(x => x.Key == "access-devices").Status.Should().Be(ELeaseTransitionItemStatus.Pending);
        (await service.List(null, null, null)).Data!.Single().HandoffRecipients.Should().BeEmpty();
    }

    [Fact]
    public async Task ReschedulingPickup_RejectsAnOlderRevision_AndAllowsAnExactRetry()
    {
        await using var db = await CreateMoveInRental();
        var service = CreateService(db);
        var checklist = await CreateMoveInChecklist(service);
        var first = await service.SaveHandoffSchedule(checklist.Id, PickupSchedule());
        var change = PickupSchedule();
        change.Location = "Side entrance";
        change.ExpectedScheduleRevision = first.Data!.HandoffSchedule!.Revision;

        var rescheduled = await service.SaveHandoffSchedule(checklist.Id, change);
        var retried = await service.SaveHandoffSchedule(checklist.Id, change);
        var rejected = await service.SaveHandoffSchedule(checklist.Id, PickupSchedule());

        rescheduled.Data!.HandoffSchedule!.Location.Should().Be("Side entrance");
        retried.Data!.HandoffSchedule!.Revision.Should().Be(rescheduled.Data.HandoffSchedule.Revision);
        rejected.StatusCode.Should().Be(409);
    }

    [Fact]
    public async Task EmailingPickup_RequiresTheReviewedRecipients_AndDoesNotResendAcceptedEmail()
    {
        await using var db = await CreateMoveInRental();
        var email = new Mock<IEmailService>(MockBehavior.Strict);
        email.Setup(x => x.SubmitEmailAsync("updated@example.com", It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>(), It.IsAny<string?>()))
            .ReturnsAsync(new EmailSubmissionResult(true, "test", "handoff-message"));
        var service = CreateService(db, email.Object);
        var checklist = await CreateMoveInChecklist(service);
        var saved = await service.SaveHandoffSchedule(checklist.Id, PickupSchedule());

        var tenant = await db.Tenants.SingleAsync();
        tenant.Email = "updated@example.com";
        await db.SaveChangesAsync();

        var stale = await service.EmailHandoffSchedule(checklist.Id, new SendHandoffScheduleEmailDto
            { ScheduleRevision = saved.Data!.HandoffSchedule!.Revision! });
        stale.StatusCode.Should().Be(409);
        email.VerifyNoOtherCalls();

        var current = await service.Get(checklist.Id);
        var request = new SendHandoffScheduleEmailDto { ScheduleRevision = current.Data!.HandoffSchedule!.Revision! };
        var sent = await service.EmailHandoffSchedule(checklist.Id, request);
        var retried = await service.EmailHandoffSchedule(checklist.Id, request);

        sent.Data!.HandoffSchedule!.EmailStatus.Should().Be("sent");
        retried.Data!.HandoffSchedule!.EmailStatus.Should().Be("sent");
        email.Verify(x => x.SubmitEmailAsync("updated@example.com", It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>(), It.IsAny<string?>()), Times.Once);
    }

    private static async Task<DataContext> CreateMoveInRental()
    {
        var db = new DataContext(new DbContextOptionsBuilder<DataContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Properties.Add(new Property { Id = 3, Name = "Maple House", LandlordId = 42, OrganizationId = 7, PropertyType = EPropertyType.MultiUnit });
        db.Units.Add(new Unit { Id = 12, Name = "Unit 2", PropertyId = 3, OrganizationId = 7 });
        db.Leases.Add(new Lease { Id = 19, UnitId = 12, OrganizationId = 7 });
        db.Tenants.Add(new Tenant { Id = 21, Firstname = "Taylor", Lastname = "Morgan", Email = "tenant@example.com", OrganizationId = 7 });
        db.TenantLeases.Add(new TenantLease { LeaseId = 19, TenantId = 21 });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<LoadLeaseTransitionChecklistDto> CreateMoveInChecklist(LeaseTransitionChecklistService service)
    {
        var created = await service.Create(new CreateLeaseTransitionChecklistDto
            { PropertyId = 3, LeaseId = 19, Phase = ELeaseTransitionPhase.MoveIn, RequestId = "pickup-test" });
        created.Success.Should().BeTrue();
        return created.Data!;
    }

    private static SaveHandoffScheduleDto PickupSchedule() => new()
    {
        PickupLocalDateTime = "2026-12-01T15:30", TimeZone = "America/New_York", Location = "Building lobby"
    };

    private static LeaseTransitionChecklistService CreateService(DataContext db, IEmailService? email = null)
    {
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetCurrentUser()).ReturnsAsync(new LoadUserDto { Id = 42 });
        var context = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        context.HttpContext.Items["OrganizationId"] = 7L;
        return new LeaseTransitionChecklistService(db, users.Object, Mock.Of<IOrganizationChecklistItemRepository>(), context, email ?? Mock.Of<IEmailService>());
    }
}
