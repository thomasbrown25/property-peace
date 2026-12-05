import ApiClient from './client.js';

export class AIFollowUpAPI {
  constructor(apiClient) {
    this.client = apiClient;
  }

  async sendAIFollowUp(actionType, entityId, context = null) {
    return this.client.post('/api/AIFollowUp/send', {
      actionType,
      entityId,
      context
    });
  }

  async runOverdueRentSweep() {
    return this.client.post('/api/ai-copilot/agents/overdue-rent-sweep');
  }

  async getCollectionsHistory(page = 1, pageSize = 20) {
    return this.client.get(`/api/ai-copilot/agents/collections-history?page=${page}&pageSize=${pageSize}`);
  }

  async getAgentDashboardSummary() {
    return this.client.get('/api/ai-copilot/agents/dashboard-summary');
  }

  async chat(message, conversationId, clientRequestId, { contextMaintenanceRequestId } = {}) {
    return this.client.post('/api/ai-copilot/chat', {
      message,
      ...(conversationId !== undefined && conversationId !== null ? { conversationId } : {}),
      ...(contextMaintenanceRequestId != null ? { contextMaintenanceRequestId } : {}),
      clientRequestId
    });
  }

  async streamChat(message, conversationId, clientRequestId, {
    forceNewConversation, propertyId, contextPropertyId, confirmedContextPropertyId, propertyContextChoiceMessageId, contextMaintenanceRequestId, contextChecklistId,
    contextHandoffChecklistId, contextLeaseId, contextListingId, clientTimeZone, voiceMode, ...options
  } = {}) {
    return this.client.streamNdjson(
      '/api/ai-copilot/chat/stream',
      {
        message,
        ...(conversationId !== undefined && conversationId !== null ? { conversationId } : {}),
        ...(forceNewConversation ? { forceNewConversation: true } : {}),
        ...(propertyId != null ? { propertyId } : {}),
        ...(contextPropertyId != null ? { contextPropertyId } : {}),
        ...(confirmedContextPropertyId != null ? { confirmedContextPropertyId } : {}),
        ...(propertyContextChoiceMessageId != null ? { propertyContextChoiceMessageId } : {}),
        ...(contextMaintenanceRequestId != null ? { contextMaintenanceRequestId } : {}),
        ...(contextChecklistId != null ? { contextChecklistId } : {}),
        ...(contextHandoffChecklistId != null ? { contextHandoffChecklistId } : {}),
        ...(contextLeaseId != null ? { contextLeaseId } : {}),
        ...(contextListingId != null ? { contextListingId } : {}),
        ...(clientTimeZone ? { clientTimeZone } : {}),
        ...(voiceMode ? { voiceMode: true } : {}),
        clientRequestId
      },
      options
    );
  }

  async getConversations(includeArchived = false, options) {
    return this.client.get(`/api/ai-copilot/conversations?includeArchived=${includeArchived}`, options);
  }

  async getConversation(id, options) {
    return this.client.get(`/api/ai-copilot/conversations/${id}`, options);
  }

  async deleteConversation(id) {
    return this.client.delete(`/api/ai-copilot/conversations/${id}`);
  }

  async archiveConversation(id, options) {
    return this.client.post(`/api/ai-copilot/conversations/${id}/archive`, undefined, options);
  }

  async confirmAction(id, options) {
    return this.client.post(`/api/ai-copilot/confirmations/${id}/confirm`, undefined, options);
  }

  async declineAction(id, options) {
    return this.client.post(`/api/ai-copilot/confirmations/${id}/decline`, undefined, options);
  }
}

export default AIFollowUpAPI;
