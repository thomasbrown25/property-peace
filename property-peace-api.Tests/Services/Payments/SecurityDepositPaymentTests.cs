using System.Text.Json;
using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Payment;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.GeneralLedger;
using brownstone_hub_api.Repositories.Payments;
using brownstone_hub_api.Services.AccountMappingService;
using brownstone_hub_api.Services.GeneralLedgerService;
using brownstone_hub_api.Services.Payments;
using brownstone_hub_api.Services.PaymentService;
using brownstone_hub_api.Tests.Helpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace brownstone_hub_api.Tests.Services.Payments;

public sealed class SecurityDepositPaymentTests : IDisposable
{
    private static readonly DateTime PaymentDate = new(2026, 11, 15, 12, 0, 0);
    private readonly DataContext db = DbContextFactory.Create();
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly PaymentRepository repository;
    private readonly PaymentService service;

    public SecurityDepositPaymentTests()
    {
        var mapper = MapperFactory.Create();
        repository = new PaymentRepository(db, NullLogger<PaymentRepository>.Instance, mapper);
        var accounts = new Mock<IAccountMappingService>();
        accounts.Setup(a => a.GetRentIncomeAccountAsync(10)).ReturnsAsync(
            new Account { Id = 4000, OrganizationId = 10, AccountCode = "4000", AccountType = EAccountType.Income });
        accounts.Setup(a => a.GetDepositLiabilityAccountAsync(10)).ReturnsAsync(
            new Account { Id = 2100, OrganizationId = 10, AccountCode = "2100", AccountType = EAccountType.Liability });
        var ledger = new GeneralLedgerService(new GeneralLedgerRepository(db), mapper, NullLogger<GeneralLedgerService>.Instance);
        service = new PaymentService(repository, accounts.Object, ledger, db, NullLogger<PaymentService>.Instance);
    }

    [Fact]
    public async Task ManualDeposit_RecordsEveryReceipt_ButOnlyCreditsTheAmountOwed()
    {
        await Seed();
        foreach (var amount in new[] { 350, 700, 1000 })
        {
            var result = await service.AddManualPayment(DepositRequest(amount), 10);
            result.Success.Should().BeTrue(result.Message ?? "");
        }

        var history = await repository.GetAllPaymentsByOrganizationId(10);
        history.Should().HaveCount(3).And.OnlyContain(p => p.DepositId.HasValue && p.PaymentDate == PaymentDate);
        var receipts = await db.Deposits.ToListAsync();
        receipts.Select(d => d.Id).Should().BeEquivalentTo(history.Select(p => p.DepositId!.Value));
        receipts.Sum(d => d.Amount).Should().Be(2050m);
        db.GeneralLedgerEntries.Should().HaveCount(3).And.OnlyContain(e => e.AccountId == 2100 && e.Description == "Deposit Receipt");
        (await repository.GetRentPaymentsByLeaseId(1)).Should().BeEmpty();
        var charge = await DepositCharge();
        charge.Paid.Should().Be(1000m);
        charge.Remaining.Should().Be(0m);
    }

    [Fact]
    public async Task Reclassification_KeepsPaymentIdentity_AndSynchronizesEditsAndDeletion()
    {
        await Seed();
        var original = await service.AddManualPayment(new AddPaymentDto
        {
            LeaseId = 1, Amount = 350m, PaymentDate = PaymentDate, CreatedByUserId = 20
        }, 10);
        original.Success.Should().BeTrue(original.Message ?? "");
        var paymentId = original.Data!.Single().Id;
        var postingId = db.GeneralLedgerEntries.Single().Id;
        var reclassify = JsonSerializer.Deserialize<UpdatePaymentDto>("""{"applyToSecurityDeposit":true}""", WebJson)!;
        (await service.UpdatePayment(paymentId, reclassify, 10)).Success.Should().BeTrue();
        (await service.UpdatePayment(paymentId, reclassify, 10)).Success.Should().BeTrue();
        db.Payments.Should().ContainSingle(p => p.Id == paymentId && p.DepositId.HasValue && p.PaymentDate == PaymentDate);
        db.GeneralLedgerEntries.Should().ContainSingle(e => e.Id == postingId && e.AccountId == 2100);
        db.Deposits.Should().ContainSingle();
        (await DepositCharge()).Paid.Should().Be(350m);

        (await service.UpdatePayment(paymentId, new UpdatePaymentDto { Amount = 700m, PaymentDate = PaymentDate.AddDays(1) }, 10))
            .Success.Should().BeTrue();
        (await DepositCharge()).Paid.Should().Be(700m);
        db.Deposits.Should().ContainSingle(d => d.Amount == 700m && d.ReceivedDate == PaymentDate.AddDays(1));
        db.GeneralLedgerEntries.Should().ContainSingle(e => e.Id == postingId && e.Amount == 700m);

        (await service.DeletePayment(paymentId, 20)).Success.Should().BeTrue();
        (await DepositCharge()).Paid.Should().Be(0m);
        db.Deposits.Should().BeEmpty();
        db.GeneralLedgerEntries.Should().BeEmpty();
    }

    [Fact]
    public async Task ManualDeposit_RejectsNonpositiveAmountAndLeaseWithoutSecurityDeposit()
    {
        await Seed();
        (await service.AddManualPayment(DepositRequest(0), 10)).Success.Should().BeFalse();
        var lease = await db.Leases.FindAsync(1L);
        lease!.DepositAmount = null;
        await db.SaveChangesAsync();
        (await service.AddManualPayment(DepositRequest(350), 10)).Success.Should().BeFalse();
        db.Payments.Should().BeEmpty();
        db.Deposits.Should().BeEmpty();
        db.GeneralLedgerEntries.Should().BeEmpty();
    }

    private async Task<LeaseChargeDto> DepositCharge() =>
        (await new LeaseChargeLedger(db).ForLandlord(1, 10, PaymentDate))!.Single(c => c.Type == "Deposit");

    private static AddPaymentDto DepositRequest(int amount)
    {
        var request = JsonSerializer.Deserialize<AddPaymentDto>("""{"applyToSecurityDeposit":true}""", WebJson)!;
        request.LeaseId = 1;
        request.Amount = amount;
        request.PaymentDate = PaymentDate;
        return request;
    }

    private async Task Seed()
    {
        db.Organizations.Add(new Organization { Id = 10, Name = "Owner", IsActive = true });
        db.Properties.Add(new Property { Id = 1, Name = "Home", OrganizationId = 10 });
        db.Units.Add(new Unit { Id = 1, Name = "Main", PropertyId = 1 });
        db.Leases.Add(new Lease { Id = 1, UnitId = 1, OrganizationId = 10, DepositAmount = 1000m,
            StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2027, 9, 30), RentAmount = 1200m, RentDueDay = 1 });
        await db.SaveChangesAsync();
    }

    public void Dispose() => db.Dispose();
}
