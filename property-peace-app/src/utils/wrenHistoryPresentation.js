const REDACTION_MARKER_ONLY = /^\s*\[(PERSON|ADDRESS)\]\s*[?!.]?\s*$/;
const LEGACY_RETRY_MESSAGE = 'This older Wren answer may be incomplete or out of date. Ask the question again for a current answer.';

export function presentPersistedWrenAssistantMessage(role, content) {
  if (String(role).toLowerCase() !== 'assistant' || typeof content !== 'string') return content;

  // Defense in depth for history written before server-side response receipts. Only
  // identify the old assistant identity—Percy may be a real tenant name.
  if (/\b(?:i(?:'m| am)|as)\s+percy\b|\bpercy ai\b|\bin percy right now\b/i.test(content) ||
    /rent collection (?:is )?unavailable/i.test(content)) {
    return LEGACY_RETRY_MESSAGE;
  }

  return content;
}

export function presentPersistedWrenUserMessage(role, content) {
  if (String(role).toLowerCase() !== 'user' || typeof content !== 'string') return content;
  if (REDACTION_MARKER_ONLY.test(content)) return 'This earlier question hid a property or tenant name. Ask it again for a current answer.';

  if (/\[(PERSON|ADDRESS)\]/.test(content)) {
    return 'This earlier question hid a property or tenant name. Ask it again for a current answer.';
  }

  return content;
}
