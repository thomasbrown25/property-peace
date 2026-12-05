using FluentAssertions;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenMaintenanceContextContractTests
{
    private static string MaintenanceSource()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var source = Path.Combine(directory.FullName, "property-peace-api", "Services", "AICopilotService", "AICopilotService.Maintenance.cs");
            if (File.Exists(source)) return File.ReadAllText(source);
        }

        throw new DirectoryNotFoundException("Could not locate the AICopilot maintenance source file.");
    }

    [Fact]
    public void GenericMaintenanceContext_DoesNotAdvertiseAnIncompleteSampleAsASeparateTotal()
    {
        var source = MaintenanceSource();

        source.Should().NotContain("TotalMatchingRequests");
        source.Should().NotContain("IncludedRequestCount");
    }
}
