const REDACTION_MARKER_ONLY = /^\s*\[(PERSON|ADDRESS)\]\s*[?!.]?\s*$/;

export function presentPersistedWrenUserMessage(role, content) {
  if (String(role).toLowerCase() !== 'user' || typeof content !== 'string') return content;
  if (REDACTION_MARKER_ONLY.test(content)) return 'This earlier question hid a property or tenant name. Ask it again for a current answer.';

  if (/\[(PERSON|ADDRESS)\]/.test(content)) {
    return 'This earlier question hid a property or tenant name. Ask it again for a current answer.';
  }

  return content;
}
