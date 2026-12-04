import type { MaintenanceRequest } from '../../api/maintenanceAPI';

/** Lists can contain the same request through more than one API projection. Keep the first row for each persisted request. */
export const dedupeMaintenanceRequests = (requests: MaintenanceRequest[]): MaintenanceRequest[] => {
  const seen = new Set<string>();
  return requests.filter((request) => {
    const id = request.id ?? request.Id;
    if (id == null) return true;
    const key = String(id);
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
};

/** A property list must never include requests without a matching property ID. */
export const forProperty = (requests: MaintenanceRequest[], propertyId?: string): MaintenanceRequest[] => {
  const scoped = propertyId ? requests.filter((request) => {
    const id = request.propertyId ?? request.PropertyId;
    return id != null && String(id) === propertyId;
  }) : requests;
  return dedupeMaintenanceRequests(scoped);
};
