const readField = (value, lower, upper) => value?.[lower] ?? value?.[upper];

export function readWrenResponseScope(value) {
  const hasScope = Object.hasOwn(value ?? {}, 'responseScope') || Object.hasOwn(value ?? {}, 'ResponseScope');
  const scope = readField(value, 'responseScope', 'ResponseScope');
  if (!hasScope || scope == null) return undefined;

  const propertyId = readField(scope, 'propertyId', 'PropertyId');
  if (propertyId == null) return { propertyId: null };
  return /^[1-9]\d*$/.test(String(propertyId)) ? { propertyId: String(propertyId) } : undefined;
}

export function latestWrenResponseScope(messages) {
  for (let index = (messages?.length ?? 0) - 1; index >= 0; index -= 1) {
    const scope = readWrenResponseScope(messages[index]);
    if (scope !== undefined) return scope;
  }

  return undefined;
}
