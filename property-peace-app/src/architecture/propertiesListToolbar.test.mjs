import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { filterToolbarSearchSx, getFilterToolbarGridSx } from '../themes/filterControlStyles.js';

const propertiesPage = new URL('../pages/landlord/properties.jsx', import.meta.url);

test('property search and filters use the shared control style above the property list', async () => {
  const source = await readFile(propertiesPage, 'utf8');
  const filters = source.indexOf('data-testid="property-filters"');
  const table = source.indexOf('data-testid="property-table"');

  assert.ok(filters >= 0 && table > filters);
  const toolbar = source.slice(filters, table);
  assert.match(toolbar, /<TextField\b[\s\S]*?placeholder="Search properties, addresses, or units"[\s\S]*?type="search"[\s\S]*?input: \{\s*sx: filterControlSx/);
  assert.match(toolbar, /<Box sx=\{getFilterToolbarGridSx\(\[118, 145, 148, 158\]\)\}/);
  assert.match(toolbar, /sx=\{filterToolbarSearchSx\}/);
  assert.doesNotMatch(toolbar, /overflowX:/);
  const dropdowns = [...toolbar.matchAll(/<Select\b[\s\S]*?<\/Select>/g)].map(([dropdown]) => dropdown);
  assert.deepEqual(dropdowns.map((dropdown) => dropdown.match(/value=\{(\w+)\}/)?.[1]), ['status', 'occupancy', 'attention', 'sort']);
  for (const dropdown of dropdowns) {
    assert.match(dropdown, /sx=\{filterControlSx\}/);
  }
});

test('the shared toolbar spans both mobile columns with search and fits all controls in one desktop row', () => {
  const grid = getFilterToolbarGridSx([118, 145, 148, 158]);
  assert.equal(grid.display, 'grid');
  assert.equal(grid.gridTemplateColumns.xs, 'repeat(2, minmax(0, 1fr))');
  assert.equal(grid.gridTemplateColumns.md, 'minmax(0, 1fr) minmax(118px, max-content) minmax(145px, max-content) minmax(148px, max-content) minmax(158px, max-content)');
  assert.deepEqual(filterToolbarSearchSx.gridColumn, { xs: '1 / -1', md: 'auto' });
});
