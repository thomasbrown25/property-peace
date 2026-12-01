const normalize = (value) => String(value ?? '').toLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim();

export function readWrenPropertyContextChoice(value) {
  const read = (key) => value?.[key] ?? value?.[key[0].toUpperCase() + key.slice(1)];
  const chatPropertyId = String(read('chatPropertyId') ?? '');
  const pagePropertyId = String(read('pagePropertyId') ?? '');
  const chatPropertyName = read('chatPropertyName');
  const pagePropertyName = read('pagePropertyName');
  if (!/^[1-9]\d*$/.test(chatPropertyId) || !/^[1-9]\d*$/.test(pagePropertyId) || chatPropertyId === pagePropertyId ||
    typeof chatPropertyName !== 'string' || typeof pagePropertyName !== 'string') return null;
  return { chatPropertyId, chatPropertyName, pagePropertyId, pagePropertyName };
}

export function chooseWrenPropertyContext(answer, choice) {
  const phrase = normalize(answer);
  if (['the first one', 'first one', 'first', 'the chat property', 'the original property'].includes(phrase)) return choice.chatPropertyId;
  if (['the second one', 'second one', 'second', 'this property', 'current property', 'the open property', 'the one i have open'].includes(phrase)) return choice.pagePropertyId;

  const matches = [
    [choice.chatPropertyId, choice.chatPropertyName], [choice.pagePropertyId, choice.pagePropertyName]
  ].filter(([, label]) => {
    const name = normalize(label).replace(/ property$/, '');
    const padded = ` ${phrase} `;
    return name.length >= 3 && padded.includes(` ${name} `) && !padded.includes(` not ${name} `);
  });
  return matches.length === 1 ? matches[0][0] : null;
}
