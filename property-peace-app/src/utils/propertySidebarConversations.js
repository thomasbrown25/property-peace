import { sortWrenConversationsMostRecentFirst } from './wrenConversations.js';

const readField = (value, camelCaseKey, pascalCaseKey) => value?.[camelCaseKey] ?? value?.[pascalCaseKey];

export const getConversationId = (conversation) => readField(conversation, 'id', 'Id');

export const getConversationTitle = (conversation) => readField(conversation, 'title', 'Title') || 'Untitled conversation';

const chatSuffixPattern = /(?:\s*·\s*chat\s+\d+\s*)+$/i;

export function getConversationSidebarTitle(conversation) {
  const conversationId = getConversationId(conversation);
  const title = getConversationTitle(conversation).replace(chatSuffixPattern, '').trim() || 'Untitled conversation';
  const suffix = conversationId == null ? '' : `· chat ${conversationId}`;

  return {
    title,
    suffix,
    fullTitle: suffix ? `${title} ${suffix}` : title
  };
}

export function getWorkspaceConversations(conversations = []) {
  return sortWrenConversationsMostRecentFirst(
    conversations.filter((conversation) => !readField(conversation, 'isArchived', 'IsArchived'))
  );
}

export function getGeneralConversations(conversations = []) {
  return sortWrenConversationsMostRecentFirst(
    conversations.filter((conversation) => {
      const propertyId = readField(conversation, 'propertyId', 'PropertyId');
      const archived = readField(conversation, 'isArchived', 'IsArchived');
      return !archived && propertyId == null;
    })
  );
}

export function getPropertyConversations(conversations = [], propertyId) {
  return sortWrenConversationsMostRecentFirst(
    conversations.filter((conversation) => {
      const conversationPropertyId = readField(conversation, 'propertyId', 'PropertyId');
      const archived = readField(conversation, 'isArchived', 'IsArchived');
      return !archived && conversationPropertyId != null && String(conversationPropertyId) === String(propertyId);
    })
  );
}

export function getCollapsedConversations(conversations = [], limit, selectedConversationId = null) {
  const visible = conversations.slice(0, limit);
  if (selectedConversationId == null || visible.some((conversation) =>
    String(getConversationId(conversation)) === String(selectedConversationId))) return visible;
  const selected = conversations.find((conversation) => String(getConversationId(conversation)) === String(selectedConversationId));
  return selected && visible.length > 0 ? [...visible.slice(0, -1), selected] : visible;
}
