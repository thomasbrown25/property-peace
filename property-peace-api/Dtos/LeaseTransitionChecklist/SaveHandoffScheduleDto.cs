using System.ComponentModel.DataAnnotations;

namespace brownstone_hub_api.Dtos.LeaseTransitionChecklist
{
    public sealed class SaveHandoffScheduleDto
    {
        [Required, MaxLength(16)]
        public string PickupLocalDateTime { get; set; } = string.Empty;

        [Required, MaxLength(100)]
        public string TimeZone { get; set; } = string.Empty;

        [Required, MaxLength(240)]
        public string Location { get; set; } = string.Empty;

        [MaxLength(1000)]
        public string? Instructions { get; set; }

        [StringLength(64, MinimumLength = 64)]
        public string? ExpectedScheduleRevision { get; set; }
    }
}
