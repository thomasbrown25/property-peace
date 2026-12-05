const propertyId = (value) => /^[1-9]\d*$/.test(String(value ?? '')) ? String(value) : null;

export function isWrenScopeSwitchCommand(prompt) {
  return /^\s*(?:(?:switch|change)\s+(?:(?:(?:my|our|this|the)\s+)?(?:chat\s+scope|property\s+scope|chat|property|properties|scope)\s+)?to\s+\S|(?:use|select)\s+(?:the\s+)?(?:property|scope)\s+\S)/i.test(prompt);
}

export function getWrenScopeSwitch({ conversationId, currentPropertyId, propertyId: requestedPropertyId }) {
  const currentId = propertyId(currentPropertyId);
  if (requestedPropertyId != null && propertyId(requestedPropertyId) == null) return { kind: 'none' };
  const requestedId = propertyId(requestedPropertyId);
  if (currentId === requestedId) return { kind: 'none' };
  if (conversationId == null) return { kind: 'local', propertyId: requestedId };
  return {
    kind: 'message',
    prompt: requestedId == null
      ? 'Switch my scope to all properties.'
      : `Switch my scope to property #${requestedId}.`
  };
}
