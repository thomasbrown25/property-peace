import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { groupRecentPropertyActivity, parseActivityDate } from './propertyActivityDates.mjs';

const require = createRequire(import.meta.url);
const { parse } = require('@babel/parser');
const story = readFileSync(new URL('./PropertyStory.jsx', import.meta.url), 'utf8');
const overview = readFileSync(new URL('./PropertyOverview.jsx', import.meta.url), 'utf8');
const activity = readFileSync(new URL('../../../pages/landlord/property-activity.jsx', import.meta.url), 'utf8');
const recentActivity = readFileSync(new URL('./PropertyRecentActivity.jsx', import.meta.url), 'utf8');

test('overview renders recent activity while the full history retains its filters', () => {
  for (const source of [story, overview, activity, recentActivity]) {
    parse(source, { sourceType: 'module', plugins: ['jsx'] });
  }
  assert.match(overview, /<PropertyStory property=\{property\} propertyId=\{propertyId\} compact \/>/);
  assert.match(activity, /<PropertyStory property=\{property\} propertyId=\{propertyId\} \/>/);
  assert.match(story, /<PropertyRecentActivity\b[^>]*groups=\{groupRecentPropertyActivity\(items\)\}/);
  assert.match(story, /<PropertyActivityHistory items=\{items\}/);
  assert.match(story, /<ToggleButtonGroup\b/);
  assert.match(story, /RANGES\.map\(/);
  assert.match(story, /filtered\.map\(\(item, idx\) =>/);
  assert.doesNotMatch(story, /\.slice\(0,\s*\d+\)/);
  assert.doesNotMatch(recentActivity, /ToggleButton|rangeIdx/);
});

test('recent activity rows expand and link to full property activity', () => {
  assert.match(recentActivity, /(?:<details\b|component="details")/);
  assert.match(recentActivity, /(?:<summary\b|component="summary")/);
  assert.match(recentActivity, /renderDetails\(item\)/);
  assert.match(recentActivity, /to=\{`\/landlord\/property-activity\/\$\{propertyId\}`\}/);
  assert.match(recentActivity, /View all activity/);
});

test('recent activity takes ten events before grouping, including older events and separate same-day receipts', () => {
  const items = [
    ['rent-a', '2024-11-07T20:00:00'],
    ['rent-b', '2024-11-07T13:00:00'],
    ['maintenance', '2024-10-01T08:00:00'],
    ['lease', '2024-09-01'],
    ['rent-c', '2024-08-01T20:00:00'],
    ['rent-d', '2024-08-01T13:00:00'],
    ['older', '2024-07-01'],
    ['june-a', '2024-06-01T20:00:00'],
    ['june-b', '2024-06-01T13:00:00'],
    ['may-a', '2024-05-01T20:00:00'],
    ['may-b', '2024-05-01T13:00:00']
  ].map(([id, date]) => ({ id, date: parseActivityDate(date) }));

  const groups = groupRecentPropertyActivity(items, new Date(2026, 10, 29));
  assert.deepEqual(groups.map(({ key, items: groupItems }) => [key, groupItems.map(({ id }) => id)]), [
    ['2024-11-07', ['rent-a', 'rent-b']],
    ['2024-10-01', ['maintenance']],
    ['2024-09-01', ['lease']],
    ['2024-08-01', ['rent-c', 'rent-d']],
    ['2024-07-01', ['older']],
    ['2024-06-01', ['june-a', 'june-b']],
    ['2024-05-01', ['may-a']]
  ]);
  assert.equal(groups[0].label, 'Nov 7, 2024');
  assert.deepEqual(groupRecentPropertyActivity([]), []);
});

test('date-only events stay on their local calendar date and group with local timestamps', () => {
  const evening = new Date(2026, 10, 7, 23, 45);
  const parsedDateOnly = parseActivityDate('2026-11-07');
  assert.deepEqual(parsedDateOnly, new Date(2026, 10, 7));
  assert.deepEqual(parseActivityDate(evening.toISOString()), evening);
  assert.equal(parseActivityDate('not-a-date'), null);
  const groups = groupRecentPropertyActivity([{ date: evening }, { date: parsedDateOnly }], evening);
  assert.deepEqual(groups.map(({ key, items }) => [key, items.length]), [['2026-11-07', 2]]);
  assert.equal(groups[0].label, 'Nov 7');
});

test('timeline dot resolves its icon metadata for every activity type', () => {
  const dot = story.match(/function TimelineDot\(\{ type, isLast \}\) \{([\s\S]*?)\n\}/)?.[1];
  assert.ok(dot, 'timeline dot component exists');
  assert.match(dot, /const meta = TYPE_META\[type\] \|\| TYPE_META\.maintenance;/);
  assert.match(dot, /\{meta\.icon\}/);
});

test('history retains branded rent styling and semantic maintenance badges', () => {
  assert.doesNotMatch(story, /#41a541/);
  assert.match(story, /bgcolor: item\.type === 'money' \? alpha\(theme\.palette\.brand\.mint/);
  assert.match(story, /theme\.palette\.brand\.teal/);
  assert.match(story, /theme\.palette\.brand\.mint : theme\.palette\.brand\.teal/);
  assert.match(story, /color=\{child\.priority === 'high' \? 'error' : child\.priority === 'low' \? 'default' : 'warning'\}/);
  assert.match(story, /color=\{getMaintenanceStatusMeta\(child\.maintenanceStatus\)\.color\}/);
  assert.match(story, /maintenance: \{ label: 'MAINTENANCE',\s+color: '#d97706'/);
});
