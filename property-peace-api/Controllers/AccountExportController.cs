using brownstone_hub_api.Attributes;
using brownstone_hub_api.Helpers;
using brownstone_hub_api.Services.AccountExport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace brownstone_hub_api.Controllers;

[ApiController]
[Route("api/account-export")]
[Authorize(Roles = "Landlord,Admin")]
[RequireOrganizationRole("Owner", "Manager")]
public sealed class AccountExportController(AccountExportService exports) : ControllerBase
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Export([FromQuery] string? format, CancellationToken cancellationToken)
    {
        var organizationId = this.GetCurrentOrganizationIdOrForbid();
        if (organizationId is not > 0) return StatusCode(StatusCodes.Status403Forbidden);

        var exportFormat = format?.Trim().ToLowerInvariant() switch
        {
            null or "csv" => AccountExportFormat.Csv,
            "excel" => AccountExportFormat.Excel,
            "json" => AccountExportFormat.Json,
            _ => (AccountExportFormat?)null
        };
        if (exportFormat is null) return BadRequest(new { Message = "Select CSV, Excel, or JSON." });

        var export = await exports.CreateAsync(organizationId.Value, exportFormat.Value, cancellationToken);
        return File(export.Content, export.ContentType, export.FileName);
    }
}
