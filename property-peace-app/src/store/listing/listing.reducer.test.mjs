import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { LISTING_ACTION_TYPES } from './listing.types.js';

const source = readFileSync(new URL('./listing.reducer.js', import.meta.url), 'utf8')
  .replace(/^import .*;\r?\n/m, '')
  .replace('export default listingReducer;', 'return listingReducer;');
const reducer = new Function('LISTING_ACTION_TYPES', source)(LISTING_ACTION_TYPES);

test('replaying listing creation updates the existing row and keeps other listings visible', () => {
  const create = (state, payload) => reducer(state, { type: LISTING_ACTION_TYPES.CREATE_LISTING_SUCCESS, payload });
  const first = { id: 4, propertyId: 1, status: 'Draft' };
  const second = { ...first, id: 5 };
  const replay = { ...first, id: '4', listingNumber: 'ABC123' };

  const state = create(create(create(undefined, first), second), replay);
  assert.deepEqual(state.listings, [replay, second]);
  assert.deepEqual(state.selectedListing, replay);
});
