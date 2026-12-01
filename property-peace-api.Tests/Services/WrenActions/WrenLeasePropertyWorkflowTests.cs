using System.Text.Json;
using brownstone_hub_api.Services.AICopilotService;
using brownstone_hub_api.Services.WrenActions;
using FluentAssertions;
using Xunit;

namespace property_peace_api.Tests.Services.WrenActions;

public sealed class WrenLeasePropertyWorkflowTests
{
    [Theory]
    [InlineData(WrenActionTypes.CreateLease, "wren.lease.create")]
    [InlineData(WrenActionTypes.RenewLease, "wren.lease.renew")]
    [InlineData(WrenActionTypes.UpdateProperty, "wren.property.update")]
    [InlineData(WrenActionTypes.UpdateUnit, "wren.unit.update")]
    public void ConfirmationOperations_AreBoundToTheirDedicatedIdempotencyOperations(string actionType, string expected)
    {
        AICopilotService.LeasePropertyConfirmationOperation(actionType).Should().Be(expected);
    }

    [Fact]
    public void ReadLeasePropertyDraft_RejectsExpiredDrafts()
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [AICopilotService.LeasePropertyDraftKey] = new AICopilotService.WrenLeasePropertyDraft(
                WrenActionTypes.CreateLease, 1, 2, null, null, null, null, null, null, null,
                null, null, "property", DateTime.UtcNow.AddMinutes(-1), 7)
        });

        AICopilotService.ReadLeasePropertyDraft(json).Should().BeNull();
    }

    [Fact]
    public void ReadLeasePropertyDraft_KeepsAPropertySelectionFollowUp()
    {
        var draft = new AICopilotService.WrenLeasePropertyDraft(
            WrenActionTypes.CreateLease, null, null, null, null, null, null, null, null, null,
            null, null, "property", DateTime.UtcNow.AddMinutes(10), 7);
        var json = JsonSerializer.Serialize(new Dictionary<string, object> { [AICopilotService.LeasePropertyDraftKey] = draft });

        var restored = AICopilotService.ReadLeasePropertyDraft(json);

        restored.Should().NotBeNull();
        restored!.Awaiting.Should().Be("property");
        restored.ActionType.Should().Be(WrenActionTypes.CreateLease);
    }
}
