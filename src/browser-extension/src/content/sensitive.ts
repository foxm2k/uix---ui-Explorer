/**
 * Fields for secrets (SPEC-PHASE4 §3.6, invariant 19): `input[type=password]`, or `autocomplete` with `current-password`,
 * `new-password` or `one-time-code`. Their value is never read, not even the `value` attribute; this module only looks at
 * `type` and `autocomplete`.
 */
export function isSensitive(element: Element): boolean {
  if (element.localName === 'input' && (element.getAttribute('type') ?? '').trim().toLowerCase() === 'password') {
    return true;
  }

  const autocomplete = element.getAttribute('autocomplete');
  if (autocomplete === null) {
    return false;
  }

  return autocomplete
    .toLowerCase()
    .split(/\s+/)
    .some((token) => token === 'current-password' || token === 'new-password' || token === 'one-time-code');
}
