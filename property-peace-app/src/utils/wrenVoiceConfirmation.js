const normalize = (value) => String(value || '')
  .trim()
  .toLowerCase()
  .replace(/[’]/g, "'")
  .replace(/[.!?]+$/g, '')
  .replace(/\s+/g, ' ');

const confirmations = new Set([
  'yes',
  'yes please',
  'confirm',
  'confirm the change',
  'yes confirm',
  'yes, confirm',
  'yes, confirm the change',
  'go ahead',
  'go ahead and do it',
  'please do',
  'do it',
  'approve',
  'approve it'
]);

const declines = new Set([
  'no',
  'no thanks',
  'cancel',
  'cancel the change',
  'no cancel',
  'no, cancel',
  'never mind',
  'do not do it',
  'do not do that',
  'skip it',
  'leave it',
  'do not make the change',
  'do not make that change'
]);

const operationAliases = new Map([
  ['log', 'record'], ['add', 'record'], ['edit', 'update'], ['change', 'update'],
  ['remove', 'delete'], ['extend', 'renew']
]);

export const isTenantMessageConfirmation = (confirmation) => confirmation?.actionLabel === 'Send tenant message';

export const latestWrenConfirmation = (messages, now = Date.now()) => {
  const latest = messages.at(-1);
  const pending = messages.filter((message) => {
    const confirmation = message.pendingConfirmation;
    return message.role === 'assistant' && confirmation?.status?.toLowerCase() === 'pending' &&
      (message === latest || !isTenantMessageConfirmation(confirmation)) &&
      (!confirmation.expiresAt || Date.parse(confirmation.expiresAt) > now);
  });
  return pending.length === 1 && pending[0] === latest ? latest : null;
};

const operationConfirmation = /^(?:(?<no>no),?\s+(?:don't|do not)\s+|(?:(?:yes|yeah|yep|sure|okay),?\s+|go ahead(?:\s+and)?\s+)?(?:please\s+)?)(?<verb>record|log|add|update|edit|change|publish|create|renew|extend|delete|remove|rename|complete|send)\s+(?:it|(?:this|that|the)\s+(?:(?:rent|maintenance|tenant)\s+)?(?<record>payment|expense|lease|listing|property|unit|request|message))$/;

// Callers must still enforce the single, latest pending-action guard before using
// these natural-language confirmations to mutate a record.
export const parseWrenVoiceConfirmation = (transcript, pendingActionLabel = '') => {
  const phrase = normalize(transcript);
  if (confirmations.has(phrase)) return true;
  if (declines.has(phrase)) return false;
  const action = operationConfirmation.exec(phrase)?.groups;
  if (!action) return null;
  const [pendingVerb, ...pendingRecord] = normalize(pendingActionLabel).split(' ');
  const verb = operationAliases.get(action.verb) ?? action.verb;
  const expectedVerb = operationAliases.get(pendingVerb) ?? pendingVerb;
  if (verb !== expectedVerb || (action.record && !pendingRecord.includes(action.record))) return null;
  return !action.no;
};
