const REDACTION_LABELS = {
  PERSON: 'Name',
  ADDRESS: 'Address'
};

const REDACTION_MARKER_ONLY = /^\s*\[(PERSON|ADDRESS)\]\s*[?!.]?\s*$/;

export function presentPersistedWrenUserMessage(role, content) {
  if (String(role).toLowerCase() !== 'user' || typeof content !== 'string') return content;
  const standaloneMarker = REDACTION_MARKER_ONLY.exec(content);
  if (standaloneMarker) return `${REDACTION_LABELS[standaloneMarker[1]]} hidden for privacy.`;

  return content.replace(
    /\[(PERSON|ADDRESS)\]/g,
    (_, marker) => `(${REDACTION_LABELS[marker].toLowerCase()} hidden for privacy)`
  );
}
