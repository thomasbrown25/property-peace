using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using brownstone_hub_api.Attributes;
using brownstone_hub_api.Controllers;
using brownstone_hub_api.Data;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.AccountExport;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace brownstone_hub_api.Tests.AccountExport;

public sealed class AccountExportTests
{
    [Fact]
    public async Task ExportRequiresValidatedOrganizationAndFinanceRoles()
    {
        await using var db = CreateContext();
        var controller = CreateController(db);
        controller.HttpContext.Request.QueryString = new QueryString("?organizationId=7");

        Assert.Equal(StatusCodes.Status403Forbidden,
            Assert.IsType<StatusCodeResult>(await controller.Export("json", default)).StatusCode);

        var type = typeof(AccountExportController);
        Assert.Equal("Landlord,Admin", type.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
        Assert.Equal(new[] { "Owner", "Manager" }, type.GetCustomAttribute<RequireOrganizationRoleAttribute>()?.AllowedRoles);
        Assert.True(type.GetMethod(nameof(AccountExportController.Export))?.GetCustomAttribute<ResponseCacheAttribute>()?.NoStore);

        controller.HttpContext.Items["OrganizationId"] = 7L;
        Assert.IsType<BadRequestObjectResult>(await controller.Export("pdf", default));
    }

    [Fact]
    public async Task JsonExportsOnlySelectedOrganizationAndKeepsLinkedHistory()
    {
        await using var db = CreateContext();
        await SeedAsync(db);
        var controller = CreateController(db, 7);
        controller.HttpContext.Request.QueryString = new QueryString("?organizationId=8");

        var file = Assert.IsType<FileContentResult>(await controller.Export("json", default));
        using var document = JsonDocument.Parse(file.FileContents);
        var data = document.RootElement;

        Assert.Equal("property-peace-export.json", file.FileDownloadName);
        Assert.Equal("application/json", file.ContentType);
        Assert.Equal(10, data.GetProperty("properties")[0].GetProperty("id").GetInt64());
        Assert.True(data.GetProperty("properties")[0].GetProperty("isDeleted").GetBoolean());
        Assert.Equal(1, data.GetProperty("properties").GetArrayLength());
        Assert.Equal(1, data.GetProperty("units").GetArrayLength());
        Assert.Equal(1, data.GetProperty("tenants").GetArrayLength());
        Assert.Equal("tenant@example.test", data.GetProperty("tenants")[0].GetProperty("email").GetString());
        Assert.Equal(1, data.GetProperty("leases").GetArrayLength());
        Assert.Equal(1, data.GetProperty("tenantLeases").GetArrayLength());
        Assert.Equal(1, data.GetProperty("payments").GetArrayLength());
        Assert.Equal(1200.50m, data.GetProperty("payments")[0].GetProperty("amount").GetDecimal());
        Assert.Equal(1, data.GetProperty("expenses").GetArrayLength());
        Assert.Equal(1, data.GetProperty("deposits").GetArrayLength());
        Assert.Equal(1, data.GetProperty("leaseFees").GetArrayLength());
        Assert.DoesNotContain("pi_fixture", document.RootElement.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Foreign", document.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CsvDownloadsAsZipAndEscapesSpreadsheetFormulasAndDelimiters()
    {
        await using var db = CreateContext();
        await SeedAsync(db);

        var file = Assert.IsType<FileContentResult>(await CreateController(db, 7).Export("csv", default));
        Assert.Equal("property-peace-export.zip", file.FileDownloadName);
        Assert.Equal("application/zip", file.ContentType);
        using var stream = new MemoryStream(file.FileContents);
        using var archive = new ZipArchive(stream);
        Assert.NotNull(archive.GetEntry("tenantLeases.csv"));
        using var properties = new StreamReader(archive.GetEntry("properties.csv")!.Open());
        var csv = await properties.ReadToEndAsync();
        Assert.StartsWith("id,name,", csv);
        Assert.Contains("\"' =SUM(1,2)\"", csv, StringComparison.Ordinal);
        Assert.Contains("\"10 \"\"Main\"\"\r\nStreet\"", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExcelDownloadsAWorkbookWithTextAndNumericCellsAndHeadersOnEmptySheets()
    {
        await using var db = CreateContext();
        await SeedAsync(db);
        var file = Assert.IsType<FileContentResult>(await CreateController(db, 7).Export("excel", default));
        var emptyFile = Assert.IsType<FileContentResult>(await CreateController(db, 9).Export("excel", default));

        Assert.Equal("property-peace-export.xlsx", file.FileDownloadName);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.ContentType);
        using var workbook = SpreadsheetDocument.Open(new MemoryStream(file.FileContents), false);
        using var emptyWorkbook = SpreadsheetDocument.Open(new MemoryStream(emptyFile.FileContents), false);
        var paymentRows = Rows(workbook, "payments");
        var amountColumn = paymentRows[0].Elements<Cell>().ToList().FindIndex(cell => cell.InnerText == "amount");
        var amount = paymentRows[1].Elements<Cell>().ElementAt(amountColumn);
        Assert.Equal("1200.50", amount.InnerText);
        Assert.Equal(CellValues.Number, amount.DataType!.Value);
        var propertyName = Rows(workbook, "properties")[1].Elements<Cell>().ElementAt(1);
        Assert.Equal(CellValues.InlineString, propertyName.DataType!.Value);
        Assert.Equal(" =SUM(1,2)", propertyName.InnerText);
        Assert.Null(propertyName.CellFormula);
        Assert.Single(Rows(emptyWorkbook, "tenants"));
    }

    private static Row[] Rows(SpreadsheetDocument workbook, string name)
    {
        var part = workbook.WorkbookPart!;
        var sheet = part.Workbook.Sheets!.Elements<Sheet>().Single(sheet => sheet.Name == name);
        return ((WorksheetPart)part.GetPartById(sheet.Id!)).Worksheet.Descendants<Row>().ToArray();
    }

    private static DataContext CreateContext() => new(new DbContextOptionsBuilder<DataContext>()
        .UseInMemoryDatabase($"account-export-{Guid.NewGuid()}").Options);

    private static AccountExportController CreateController(DataContext db, long? organizationId = null)
    {
        var controller = new AccountExportController(new AccountExportService(db))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        if (organizationId.HasValue) controller.HttpContext.Items["OrganizationId"] = organizationId.Value;
        return controller;
    }

    private static async Task SeedAsync(DataContext db)
    {
        var property = new Property { Id = 10, OrganizationId = 7, LandlordId = 1, Name = " =SUM(1,2)", StreetAddress = "10 \"Main\"\r\nStreet", IsDeleted = true };
        var foreignProperty = new Property { Id = 20, OrganizationId = 8, LandlordId = 1, Name = "Foreign" };
        var unit = new Unit { Id = 100, Property = property, Name = "Owned Unit" };
        var foreignUnit = new Unit { Id = 200, Property = foreignProperty, OrganizationId = 8, Name = "Foreign Unit" };
        var mismatchedUnit = new Unit { Id = 300, Property = property, OrganizationId = 8, Name = "Foreign Unit" };
        var lease = new Lease { Id = 1000, Unit = unit, IsDeleted = true };
        var foreignLease = new Lease { Id = 2000, Unit = foreignUnit, OrganizationId = 8 };
        var mismatchedLease = new Lease { Id = 3000, Unit = unit, OrganizationId = 8 };
        var tenant = new Tenant { Id = 1, OrganizationId = 7, Firstname = "Tenant", Lastname = "Owned", Email = "tenant@example.test" };
        var foreignTenant = new Tenant { Id = 2, OrganizationId = 8, Firstname = "Tenant", Lastname = "Foreign" };
        var deletedTenant = new Tenant { Id = 3, OrganizationId = 7, Firstname = "Tenant", Lastname = "Deleted", IsDeleted = true };

        db.AddRange(property, foreignProperty, unit, foreignUnit, mismatchedUnit, lease, foreignLease, mismatchedLease,
            tenant, foreignTenant, deletedTenant,
            new TenantLease { Tenant = tenant, Lease = lease },
            new TenantLease { Tenant = foreignTenant, Lease = lease },
            new TenantLease { Tenant = tenant, Lease = foreignLease },
            new Payment { Id = 1, Lease = lease, PropertyId = 10, Amount = 1200.50m, StripePaymentIntentId = "pi_fixture", Reference = "pi_fixture" },
            new Payment { Id = 2, Lease = foreignLease, PropertyId = 10, OrganizationId = 7, Amount = 999m },
            new Payment { Id = 3, Lease = lease, PropertyId = 10, OrganizationId = 8, Amount = 999m },
            new Expense { Id = 1, OrganizationId = 7, Property = property, Amount = 50m },
            new Expense { Id = 2, OrganizationId = 7, Property = foreignProperty, Amount = 999m },
            new Expense { Id = 3, OrganizationId = 7, Property = property, Unit = mismatchedUnit, Amount = 999m },
            new Deposit { Id = 1, Lease = lease, Amount = 100m, Notes = "Recorded" },
            new LeaseFee { Id = 1, Lease = lease, Name = "Pet fee", Amount = 25m });
        await db.SaveChangesAsync();
    }
}
