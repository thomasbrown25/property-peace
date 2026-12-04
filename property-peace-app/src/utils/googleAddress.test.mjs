import assert from 'node:assert/strict';
import test from 'node:test';
import { parseGoogleAddressComponents } from './googleAddress.mjs';

test('preserves the full street and ZIP from formatted details when Google omits components', () => {
  const result = parseGoogleAddressComponents(
    [
      { types: ['route'], longText: 'Main Street' },
      { types: ['locality'], longText: 'Raleigh' },
      { types: ['administrative_area_level_1'], shortText: 'NC' },
    ],
    '123 Main Street, Raleigh, NC 27601, USA',
  );

  assert.deepEqual(result, {
    streetAddress: '123 Main Street',
    city: 'Raleigh',
    state: 'NC',
    zipCode: '27601',
  });
});

test('uses the ZIP from the final formatted-address segment instead of a five-digit house number', () => {
  const result = parseGoogleAddressComponents(
    [{ types: ['street_number'], longText: '12345' }],
    '12345 Main Street, Raleigh, NC 27601, USA',
  );

  assert.equal(result.streetAddress, '12345 Main Street');
  assert.equal(result.zipCode, '27601');
});

test('does not treat a five-digit house number as a ZIP when formatted details omit a ZIP', () => {
  const result = parseGoogleAddressComponents(
    [{ types: ['route'], longText: 'Main Street' }],
    '12345 Main Street, Raleigh, NC, USA',
  );

  assert.equal(result.streetAddress, '12345 Main Street');
  assert.equal(result.zipCode, '');
});

test('uses formatted details when Google returns no address components', () => {
  const result = parseGoogleAddressComponents([], '123 Main Street, Raleigh, NC 27601, USA');
  assert.deepEqual(result, { streetAddress: '123 Main Street', city: '', state: '', zipCode: '27601' });
});

test('uses the returned address components, including ZIP+4, when they are complete', () => {
  const result = parseGoogleAddressComponents([
    { types: ['street_number'], longText: '123' },
    { types: ['route'], longText: 'Main Street' },
    { types: ['locality'], longText: 'Raleigh' },
    { types: ['administrative_area_level_1'], shortText: 'NC' },
    { types: ['postal_code'], longText: '27601' },
    { types: ['postal_code_suffix'], longText: '1234' },
  ]);

  assert.equal(result.streetAddress, '123 Main Street');
  assert.equal(result.zipCode, '27601-1234');
});
