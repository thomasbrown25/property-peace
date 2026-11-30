using brownstone_hub_api.Dtos.LeaseTransitionChecklist;
using brownstone_hub_api.Enums;

namespace brownstone_hub_api.Services.LeaseTransitionChecklistService
{
    public interface ILeaseTransitionChecklistService
    {
        Task<ServiceResponse<List<LoadLeaseTransitionChecklistDto>>> List(long? propertyId, long? unitId, long? leaseId);
        Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> Create(CreateLeaseTransitionChecklistDto dto);
        Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> Get(long id);
        Task<ServiceResponse<List<LoadLeaseTransitionChecklistDto>>> ListLinkable(long leaseId, ELeaseTransitionPhase phase);
        Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> LinkToLease(long id, LinkLeaseTransitionChecklistDto dto);
        Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> UpdateItem(long id, string key, UpdateLeaseTransitionChecklistItemDto dto);
        Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> SaveHandoffSchedule(long id, SaveHandoffScheduleDto dto);
        Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> EmailHandoffSchedule(long id, SendHandoffScheduleEmailDto dto);
        Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> LinkConditionReport(long id, LinkConditionReportDto dto);
        Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> DetachConditionReport(long id);
    }
}
