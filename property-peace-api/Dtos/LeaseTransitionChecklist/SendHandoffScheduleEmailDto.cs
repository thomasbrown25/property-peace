using System.ComponentModel.DataAnnotations;

namespace brownstone_hub_api.Dtos.LeaseTransitionChecklist
{
    public sealed class SendHandoffScheduleEmailDto
    {
        [Required, StringLength(64, MinimumLength = 64)]
        public string ScheduleRevision { get; set; } = string.Empty;
    }
}
