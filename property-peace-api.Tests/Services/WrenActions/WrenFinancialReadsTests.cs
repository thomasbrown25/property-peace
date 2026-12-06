using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Lease;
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
using brownstone_hub_api.Services.AICopilotService;
using brownstone_hub_api.Services.ActionSuppressionService;
using brownstone_hub_api.Services.OpenAIService;
using brownstone_hub_api.Services.RentCollectionService;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenFinancialReadsTests
{
    [Fact]
    public async Task FinancialRead_UsesCashBasisIncomeAndPaidExpensesWhileExcludingDeposits()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        var service = Service(db);

        var response = await service.TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "What is my total income this year?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$19,181.00").And.Contain("excludes security deposits");
        response.Metrics.Should().ContainSingle(metric => metric.Label == "Income" && metric.Value == "19181.00");
        response.Sources.Should().ContainSingle(source => source.Kind == "finances" && source.WorkflowRoute == "/landlord/finances");
    }

    [Fact]
    public async Task FinancialRead_MonthlyReportUsesRequestedMonthAndNetCashFlow()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        var service = Service(db);

        var response = await service.TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "Draft a monthly report for December 2026.", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("December 2026").And.Contain("Income: $325.00")
            .And.Contain("Paid expenses: $40.00").And.Contain("Net cash flow: $285.00");
    }

    [Fact]
    public async Task FinancialRead_DepositBalanceUsesLeaseChargesAndClassifiedReceipts()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        var service = Service(db);

        var response = await service.TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "How much do I hold in total deposits?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$1,950.00").And.Contain("$310.00").And.Contain("$1,640.00")
            .And.Contain("$110.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Stated deposit charges" && metric.Value == "1950.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Stated security deposits" && metric.Value == "1700.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Paid against deposit charges" && metric.Value == "310.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Remaining deposit charges" && metric.Value == "1640.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Finalized deposit-type payments" && metric.Value == "110.00");
    }

    [Fact]
    public async Task FinancialRead_DepositBreakdownIncludesPortfolioTotalsAndRequestedLease()
    {
        await using var db = Db();
        SeedFinancialRecords(db, 244);

        var response = await Service(db).TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "How much do I hold in total deposits? Give me totals and a breakdown by lease 244.", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$1,950.00").And.Contain("$310.00").And.Contain("$1,640.00")
            .And.Contain("Lease 244: $1,950.00 stated, $310.00 paid, $1,640.00 remaining");
        response.Items.Should().ContainSingle(item => item.Title == "Lease 244" &&
            item.Detail == "Stated $1,950.00; paid $310.00" && item.Value == "$1,640.00");
    }

    [Fact]
    public async Task FinancialRead_AnnualSummaryAndDecemberCollectionsUseTheSameCashLedger()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        db.Payments.Single(payment => payment.Id == 15).Amount = 17_125m;
        db.Payments.Add(new Payment
        {
            Id = 30,
            OrganizationId = 71,
            LeaseId = 13,
            PropertyId = 11,
            Amount = 1_731m,
            Status = "Completed",
            PaymentDate = new DateTime(2026, 12, 6)
        });
        await db.SaveChangesAsync();

        var response = await Service(db).TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "What is my total income and expenses in 2026, and how much was collected in December?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$19,181.00").And.Contain("$1,900.00").And.Contain("$17,281.00")
            .And.Contain("$2,166.00").And.Contain("$2,056.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Income" && metric.Value == "19181.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Paid expenses" && metric.Value == "1900.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Net cash flow" && metric.Value == "17281.00");
        response.Metrics.Should().Contain(metric => metric.Label == "December 2026 posted collections" && metric.Value == "2166.00");
        response.Metrics.Should().Contain(metric => metric.Label == "December 2026 non-deposit income" && metric.Value == "2056.00");
    }

    [Theory]
    [InlineData("What is my total income and expenses in 2026, and how much was collected in December?")]
    [InlineData("What was my 2026 income and expenses and what did I collect in December?")]
    [InlineData("In 2026 what was my income and expenses, and how much did I collect in December?")]
    [InlineData("How much did I collect in December, and what were my total income and expenses in 2026?")]
    public async Task Chat_AnnualSummaryAndDecemberCollectionsAnswersBothRequestedPeriods(string question)
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        db.Payments.Single(payment => payment.Id == 15).Amount = 17_125m;
        db.Payments.Add(new Payment
        {
            Id = 30,
            OrganizationId = 71,
            LeaseId = 13,
            PropertyId = 11,
            Amount = 1_731m,
            Status = "Completed",
            PaymentDate = new DateTime(2026, 12, 6)
        });
        db.Users.Add(new User { Id = 81, FirstName = "Landlord", Email = "landlord@example.test" });
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = 71, UserId = 81, Role = "Manager", IsActive = true });
        await db.SaveChangesAsync();

        var answer = await Service(db).ChatAsync(71, 81, new()
        {
            ClientRequestId = "wren-finances-annual-and-december",
            ClientTimeZone = "America/New_York",
            Message = question
        });

        answer.Success.Should().BeTrue(answer.Message);
        answer.Data!.Content.Should().Contain("$19,181.00").And.Contain("$1,900.00").And.Contain("$17,281.00")
            .And.Contain("$2,166.00").And.Contain("$2,056.00");
        answer.Data.Sources.Should().ContainSingle(source => source.Kind == "finances");
        answer.Data.Metrics.Should().Contain(metric => metric.Label == "December 2026 posted collections" && metric.Value == "2166.00");
    }

    [Fact]
    public async Task FinancialRead_DepositBalanceIncludesTheScheduledLeaseOnItsStartDate()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        db.Leases.Add(new Lease
        {
            Id = 246,
            OrganizationId = 71,
            UnitId = 12,
            IsActive = true,
            StartDate = new DateTime(2026, 12, 15),
            EndDate = new DateTime(2027, 12, 14),
            DepositAmount = 599.89m
        });
        await db.SaveChangesAsync();

        var service = Service(db);
        var response = await service.TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 5),
            "How much do I hold in total deposits?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$1,950.00").And.NotContain("$2,549.89");
        response.Metrics.Should().Contain(metric => metric.Label == "Stated deposit charges" && metric.Value == "1950.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Paid against deposit charges" && metric.Value == "310.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Remaining deposit charges" && metric.Value == "1640.00");

        var afterStart = await service.TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "How much do I hold in total deposits?", CancellationToken.None);
        afterStart!.Metrics.Should().Contain(metric => metric.Label == "Stated deposit charges" && metric.Value == "2549.89");
    }

    [Fact]
    public async Task FinancialRead_DepositTotalUsesFinalizedReceiptsRatherThanLeaseDepositAmounts()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        db.Payments.Add(new Payment
        {
            Id = 28,
            OrganizationId = 71,
            LeaseId = 13,
            PropertyId = 11,
            DepositId = 27,
            Amount = 300m,
            Status = "Processing",
            PaymentDate = new DateTime(2026, 12, 4)
        });
        await db.SaveChangesAsync();

        var response = await Service(db).TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "How much have I received in total deposits?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$310.00").And.NotContain("$610.00");
        response.Metrics.Should().Contain(metric => metric.Label == "Paid against deposit charges" && metric.Value == "310.00");
    }

    [Fact]
    public async Task FinancialRead_DepositsReceivedIncludesPriorYearFinalizedReceiptsNetOfRefunds()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        db.Deposits.AddRange(
            new Deposit { Id = 21, OrganizationId = 71, LeaseId = 13, Amount = 500m,
                ReceivedDate = new DateTime(2025, 1, 2), RefundedDate = new DateTime(2026, 1, 4), RefundAmount = 200m },
            new Deposit { Id = 22, OrganizationId = 72, LeaseId = 13, Amount = 1000m, ReceivedDate = new DateTime(2025, 1, 2) });
        db.Payments.Add(new Payment
        {
            Id = 29,
            OrganizationId = 71,
            LeaseId = 13,
            PropertyId = 11,
            DepositId = 21,
            Amount = 500m,
            Status = "Completed",
            StripePaymentIntentId = "pi-deposit-refund",
            PaymentDate = new DateTime(2025, 1, 2)
        });
        db.StripeRentPayments.Add(new StripeRentPayment
        {
            Id = 27,
            OrganizationId = 71,
            LeaseId = 13,
            PaymentIntentId = "pi-deposit-refund",
            OperationId = "deposit-refund",
            TenantUserId = 81,
            AmountCents = 50_000,
            DestinationStripeAccountId = "acct_fixture",
            Status = StripeRentPaymentStatus.Succeeded,
            RefundedAmountCents = 20_000,
            CreatedAt = new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2026, 1, 4, 0, 0, 0, TimeSpan.Zero)
        });
        await db.SaveChangesAsync();

        var response = await Service(db).TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "How much do I hold in total deposits?", CancellationToken.None);

        response!.Content.Should().Contain("$810.00");
    }

    [Fact]
    public async Task Chat_LeaseDepositQuestionUsesTheScopedLeaseChargeLedger()
    {
        await using var db = Db();
        db.Organizations.Add(new Organization { Id = 71, Name = "Portfolio", IsActive = true });
        db.Users.Add(new User { Id = 81, FirstName = "Landlord", Email = "landlord@example.test" });
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = 71, UserId = 81, Role = "Manager", IsActive = true });
        db.Properties.Add(new Property { Id = 11, OrganizationId = 71, LandlordId = 81, Name = "Maple House" });
        db.Units.Add(new Unit { Id = 12, OrganizationId = 71, PropertyId = 11, Name = "Unit 1" });
        db.Leases.Add(new Lease { Id = 244, OrganizationId = 71, UnitId = 12, IsActive = false, StartDate = new DateTime(2025, 1, 1),
            EndDate = new DateTime(2025, 12, 31), DepositAmount = 1000m });
        db.Deposits.Add(new Deposit { Id = 14, OrganizationId = 71, LeaseId = 244, Amount = 110m, ReceivedDate = new DateTime(2026, 1, 2) });
        db.Payments.Add(new Payment { Id = 15, OrganizationId = 71, LeaseId = 244, PropertyId = 11, DepositId = 14,
            Amount = 110m, Status = "Completed", PaymentDate = new DateTime(2026, 1, 2) });
        await db.SaveChangesAsync();
        var leases = new Mock<ILeaseRepository>();
        leases.Setup(repository => repository.GetLeaseById(244, 71, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LoadLeaseDto { Id = 244, PropertyId = 11, PropertyName = "Maple House", UnitId = 12, UnitName = "Unit 1" });

        var answer = await Service(db, leases.Object).ChatAsync(71, 81, new()
        {
            ClientRequestId = "wren-lease-244-deposit", Message = "How much is the deposit for lease 244?"
        });

        answer.Success.Should().BeTrue(answer.Message);
        answer.Data!.Content.Should().Contain("$1,000.00").And.Contain("$110.00").And.Contain("$890.00");
        answer.Data.Items.Should().Contain(item => item.Title == "Stated deposit charges" && item.Value == "$1,000.00");
        answer.Data.Items.Should().Contain(item => item.Title == "Deposit paid" && item.Value == "$110.00");
        answer.Data.Items.Should().Contain(item => item.Title == "Deposit remaining" && item.Value == "$890.00");
    }

    [Fact]
    public async Task Chat_FinancialReadsRespectRoleAndUseRecordedExpenseTotal()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        var member = new OrganizationMember { OrganizationId = 71, UserId = 81, Role = "Manager", IsActive = true };
        db.Users.Add(new User { Id = 81, FirstName = "Landlord", Email = "landlord@example.test" });
        db.OrganizationMembers.Add(member);
        await db.SaveChangesAsync();
        var service = Service(db);
        var answer = await service.ChatAsync(71, 81, new()
        {
            ClientRequestId = "wren-finances-expense-manager", Message = "What are my expenses for 2026?"
        });
        answer.Data!.Content.Should().Contain("$1,900.00");
        answer.Data.Sources.Should().ContainSingle(source => source.Kind == "finances");

        member.Role = "Viewer";
        await db.SaveChangesAsync();
        var history = await service.GetConversationAsync(71, 81, answer.Data.ConversationId);
        history.Data!.Messages.Should().NotContain(message => message.Content.Contains("$1,900"));
        var denied = await service.ChatAsync(71, 81, new()
        {
            ClientRequestId = "wren-finances-expense-viewer", Message = "What are my expenses for 2026?"
        });
        denied.Data!.Content.Should().Contain("owner or manager access").And.NotContain("$1,900");
    }

    private static void SeedFinancialRecords(DataContext db, long leaseId = 13)
    {
        db.Organizations.Add(new Organization { Id = 71, Name = "Portfolio", IsActive = true });
        db.Properties.Add(new Property { Id = 11, OrganizationId = 71, LandlordId = 81, Name = "Maple House" });
        db.Units.Add(new Unit { Id = 12, OrganizationId = 71, PropertyId = 11, Name = "Unit 1" });
        db.Leases.Add(new Lease { Id = leaseId, OrganizationId = 71, UnitId = 12, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2027, 1, 1), RentAmount = 1000m,
            DepositAmount = 1700m, PetDepositAmount = 100m });
        db.LeaseDeposits.Add(new LeaseDeposit { Id = 24, OrganizationId = 71, LeaseId = leaseId, Name = "Key deposit", Amount = 150m, DueDate = new DateTime(2026, 1, 1) });
        db.Deposits.Add(new Deposit { Id = 14, OrganizationId = 71, LeaseId = leaseId, Amount = 110m, ReceivedDate = new DateTime(2026, 12, 4), Notes = "Security deposit" });
        db.Deposits.Add(new Deposit { Id = 25, OrganizationId = 71, LeaseId = leaseId, Amount = 200m, ReceivedDate = new DateTime(2026, 12, 5), Notes = "Pet deposit" });
        db.Payments.AddRange(
            new Payment { Id = 15, OrganizationId = 71, LeaseId = leaseId, PropertyId = 11, Amount = 18856m, Status = "Completed", PaymentDate = new DateTime(2026, 1, 3) },
            new Payment { Id = 16, OrganizationId = 71, LeaseId = leaseId, PropertyId = 11, Amount = 325m, FeeId = 77, Status = "Completed", PaymentDate = new DateTime(2026, 12, 4) },
            new Payment { Id = 17, OrganizationId = 71, LeaseId = leaseId, PropertyId = 11, Amount = 100m, DepositId = 14, Status = "Completed", PaymentDate = new DateTime(2026, 12, 4) },
            new Payment { Id = 21, OrganizationId = 71, LeaseId = leaseId, PropertyId = 11, Amount = 10m, DepositId = 14, Status = "Completed", PaymentDate = new DateTime(2026, 12, 20) },
            new Payment { Id = 18, OrganizationId = 71, LeaseId = leaseId, PropertyId = 11, Amount = 999m, Status = "Processing", PaymentDate = new DateTime(2026, 12, 4) });
        db.Expenses.AddRange(
            new Expense { Id = 19, OrganizationId = 71, PropertyId = 11, LandlordId = 81, Name = "Repair", Category = "Repairs", Amount = 40m, ExpenseDate = new DateTime(2026, 12, 1), IsPaid = true, PaidDate = new DateTime(2026, 12, 2) },
            new Expense { Id = 20, OrganizationId = 71, PropertyId = 11, LandlordId = 81, Name = "Unpaid bill", Category = "Utilities", Amount = 75m, ExpenseDate = new DateTime(2026, 12, 1), IsPaid = false },
            new Expense { Id = 23, OrganizationId = 71, PropertyId = 11, LandlordId = 81, Name = "Earlier expense", Category = "Repairs", Amount = 1860m, ExpenseDate = new DateTime(2026, 5, 1), IsPaid = true, PaidDate = new DateTime(2026, 5, 2) });
        db.SaveChanges();
    }

    private static DataContext Db() => new(new DbContextOptionsBuilder<DataContext>()
        .UseInMemoryDatabase($"wren-financial-{Guid.NewGuid()}", options => options.EnableNullChecks(false)).Options);

    private static AICopilotService Service(DataContext db, ILeaseRepository? leases = null) => new(
        Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), leases ?? Mock.Of<ILeaseRepository>(), Mock.Of<IPaymentRepository>(),
        Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(), Mock.Of<IChecklistRepository>(),
        Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(), Mock.Of<IUserRepository>(), db,
        Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance, Mock.Of<IRentCollectionService>());
}
