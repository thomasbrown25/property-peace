const readConversationField = (conversation, camelCaseKey, pascalCaseKey) =>
  conversation?.[camelCaseKey] ?? conversation?.[pascalCaseKey];

export function getWrenNewChatGreeting(user) {
  const firstName = [user?.firstname, user?.firstName, user?.FirstName, user?.Firstname]
    .find((name) => typeof name === 'string' && name.trim());
  return firstName ? `Hey ${firstName.trim()}, how can I help today?` : 'Hey, how can I help today?';
}

const timestampOrNull = (value) => {
  const timestamp = Date.parse(value);
  return Number.isFinite(timestamp) ? timestamp : null;
};

const latestActivityTimestamp = (conversation) =>
  timestampOrNull(readConversationField(conversation, 'updatedAt', 'UpdatedAt'))
  ?? timestampOrNull(readConversationField(conversation, 'createdAt', 'CreatedAt'))
  ?? 0;

const numericConversationId = (conversation) => {
  const id = Number(readConversationField(conversation, 'id', 'Id'));
  return Number.isFinite(id) ? id : 0;
};

const normalizedConversationId = (conversation) => {
  const id = readConversationField(conversation, 'id', 'Id');
  return id == null ? null : String(id);
};

export function sortWrenConversationsMostRecentFirst(conversations = []) {
  return [...conversations].sort((left, right) => {
    const activityDifference = latestActivityTimestamp(right) - latestActivityTimestamp(left);
    if (activityDifference !== 0) return activityDifference;

    return numericConversationId(right) - numericConversationId(left);
  });
}

// Streamed responses update the same SWR cache as fetched summaries. Keep a
// string-stable identity here because API casing and JSON decoding can make
// the same database id appear as a number in one update and a string in the
// next.
export function normalizeWrenConversationList(conversations = []) {
  const seen = new Set();
  const unique = [];
  for (const conversation of conversations) {
    const id = normalizedConversationId(conversation);
    if (id != null && seen.has(id)) continue;
    if (id != null) seen.add(id);
    unique.push(conversation);
  }
  return sortWrenConversationsMostRecentFirst(unique);
}
