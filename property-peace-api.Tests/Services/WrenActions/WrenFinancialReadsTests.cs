using brownstone_hub_api.Data;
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
    public async Task FinancialRead_DepositBalanceUsesRecordedDepositAndRefundState()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        var service = Service(db);

        var response = await service.TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "How much do I hold in total deposits?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$110.00");
        response.Metrics.Should().ContainSingle(metric => metric.Label == "Security deposits received" && metric.Value == "110.00");
    }

    [Fact]
    public async Task FinancialRead_DepositTotalUsesFinalizedReceiptsRatherThanLeaseDepositAmounts()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        db.Deposits.Add(new Deposit
        {
            Id = 24,
            OrganizationId = 71,
            LeaseId = 13,
            Amount = 300m,
            ReceivedDate = new DateTime(2026, 12, 4),
            Notes = "Lease-stated amount without a received payment"
        });
        db.Payments.Add(new Payment
        {
            Id = 25,
            OrganizationId = 71,
            LeaseId = 13,
            PropertyId = 11,
            DepositId = 24,
            Amount = 300m,
            Status = "Processing",
            PaymentDate = new DateTime(2026, 12, 4)
        });
        await db.SaveChangesAsync();

        var response = await Service(db).TryBuildFinancialReadTurnAsync(71, null, new DateTime(2026, 12, 15),
            "How much have I received in total deposits?", CancellationToken.None);

        response.Should().NotBeNull();
        response!.Content.Should().Contain("$110.00").And.NotContain("$410.00");
        response.Metrics.Should().ContainSingle(metric => metric.Value == "110.00");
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
            Id = 26,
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

        response!.Content.Should().Contain("$410.00");
    }

    [Fact]
    public async Task Chat_FinancialReadsRespectRoleAndUseRecordedExpenseTotal()
    {
        await using var db = Db();
        SeedFinancialRecords(db);
        var member = new OrganizationMember { OrganizationId = 71, UserId = 81, Role = "Manager", IsActive = true };
        db.Organizations.Add(new Organization { Id = 71, Name = "Portfolio", IsActive = true });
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

    private static void SeedFinancialRecords(DataContext db)
    {
        db.Properties.Add(new Property { Id = 11, OrganizationId = 71, LandlordId = 81, Name = "Maple House" });
        db.Units.Add(new Unit { Id = 12, OrganizationId = 71, PropertyId = 11, Name = "Unit 1" });
        db.Leases.Add(new Lease { Id = 13, OrganizationId = 71, UnitId = 12, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2027, 1, 1), RentAmount = 1000m });
        db.Deposits.Add(new Deposit { Id = 14, OrganizationId = 71, LeaseId = 13, Amount = 110m, ReceivedDate = new DateTime(2026, 12, 4), Notes = "Security deposit" });
        db.Payments.AddRange(
            new Payment { Id = 15, OrganizationId = 71, LeaseId = 13, PropertyId = 11, Amount = 18856m, Status = "Completed", PaymentDate = new DateTime(2026, 1, 3) },
            new Payment { Id = 16, OrganizationId = 71, LeaseId = 13, PropertyId = 11, Amount = 325m, FeeId = 77, Status = "Completed", PaymentDate = new DateTime(2026, 12, 4) },
            new Payment { Id = 17, OrganizationId = 71, LeaseId = 13, PropertyId = 11, Amount = 100m, DepositId = 14, Status = "Completed", PaymentDate = new DateTime(2026, 12, 4) },
            new Payment { Id = 21, OrganizationId = 71, LeaseId = 13, PropertyId = 11, Amount = 10m, DepositId = 14, Status = "Completed", PaymentDate = new DateTime(2026, 12, 20) },
            new Payment { Id = 18, OrganizationId = 71, LeaseId = 13, PropertyId = 11, Amount = 999m, Status = "Processing", PaymentDate = new DateTime(2026, 12, 4) });
        db.Expenses.AddRange(
            new Expense { Id = 19, OrganizationId = 71, PropertyId = 11, LandlordId = 81, Name = "Repair", Category = "Repairs", Amount = 40m, ExpenseDate = new DateTime(2026, 12, 1), IsPaid = true, PaidDate = new DateTime(2026, 12, 2) },
            new Expense { Id = 20, OrganizationId = 71, PropertyId = 11, LandlordId = 81, Name = "Unpaid bill", Category = "Utilities", Amount = 75m, ExpenseDate = new DateTime(2026, 12, 1), IsPaid = false },
            new Expense { Id = 23, OrganizationId = 71, PropertyId = 11, LandlordId = 81, Name = "Earlier expense", Category = "Repairs", Amount = 1860m, ExpenseDate = new DateTime(2026, 5, 1), IsPaid = true, PaidDate = new DateTime(2026, 5, 2) });
        db.SaveChanges();
    }

    private static DataContext Db() => new(new DbContextOptionsBuilder<DataContext>()
        .UseInMemoryDatabase($"wren-financial-{Guid.NewGuid()}", options => options.EnableNullChecks(false)).Options);

    private static AICopilotService Service(DataContext db) => new(
        Mock.Of<IPropertyRepository>(), Mock.Of<ITenantRepository>(), Mock.Of<ILeaseRepository>(), Mock.Of<IPaymentRepository>(),
        Mock.Of<IMaintenanceRequestRepository>(), Mock.Of<IApplicationRepository>(), Mock.Of<IChecklistRepository>(),
        Mock.Of<IConversationRepository>(), Mock.Of<IActionSuppressionService>(), Mock.Of<IUserRepository>(), db,
        Mock.Of<IOpenAIService>(), NullLogger<AICopilotService>.Instance, Mock.Of<IRentCollectionService>());
}
