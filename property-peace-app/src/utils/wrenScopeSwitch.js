const propertyId = (value) => /^[1-9]\d*$/.test(String(value ?? '')) ? String(value) : null;

export function isWrenScopeSwitchCommand(prompt) {
  const command = prompt.trim().replace(/^(?:(?:can|could|would|will)\s+you\s+)?(?:please\s+)?/i, '');
  return /^(?:(?:switch|change)\s+(?:(?:(?:my|our|this|the)\s+)?(?:chat(?:['’]s)?\s+scope|property\s+scope|chat|property|properties|scope|me|us)\s+)?(?:back\s+)?to\s+\S|(?:use|select)\s+(?:the\s+)?(?:property|scope)\s+\S)/i.test(command)
    || /^(?:reset|clear|unpin)\s+(?:(?:my|our|this|the)\s+)?(?:(?:chat(?:['’]s)?|property)\s+)?scope[.!?]*$/i.test(command)
    || /^(?:go\s+back\s+to|return\s+to)\s+(?:all\s+(?:(?:my|our|the)\s+)?properties|(?:(?:my|our|the)\s+)?(?:(?:whole|entire|full)\s+)?portfolio(?:\s+scope)?|portfolio[-\s]wide(?:\s+scope)?)[.!?]*$/i.test(command);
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
