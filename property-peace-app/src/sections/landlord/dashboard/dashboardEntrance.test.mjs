import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import {
  dashboardEntranceDelay,
  dashboardRaisedRowSx,
  dashboardRowHoverSx,
  dashboardRowLiftSx,
  dashboardSidebarItemSx,
  dashboardSidebarRowSx,
  dashboardSlideDownSx
} from './dashboardEntrance.mjs';

test('dashboard cards deal down using the lease timeline timing and easing', () => {
  assert.deepEqual(dashboardSlideDownSx['@keyframes dashboardSlideDown'], {
    from: { opacity: 0, transform: 'translateY(-28px) scale(0.98)' },
    to: { opacity: 1, transform: 'translateY(0) scale(1)' }
  });
  assert.equal(dashboardSlideDownSx.animation, 'dashboardSlideDown 420ms cubic-bezier(0.22, 1, 0.36, 1) both');
  assert.equal(dashboardSlideDownSx.animationDelay, 'var(--dashboard-deal-delay, 0ms)');
});

test('property rows stagger in display order with a bounded delay', () => {
  assert.deepEqual([0, 1, 2, 3].map(dashboardEntranceDelay), ['0ms', '75ms', '150ms', '225ms']);
  assert.equal(dashboardEntranceDelay(100), '450ms');
});

test('reduced motion disables the entrance without hiding content', () => {
  assert.deepEqual(dashboardSlideDownSx['@media (prefers-reduced-motion: reduce)'], { animation: 'none' });
  assert.equal(dashboardSlideDownSx.opacity, undefined);
  assert.equal(dashboardSlideDownSx.transform, undefined);
});

test('both the attention list and stable-keyed property rows use the entrance', () => {
  const source = readFileSync(new URL('./OwnerTodayHome.jsx', import.meta.url), 'utf8');
  const attention = readFileSync(new URL('./OwnerNeedsAttention.jsx', import.meta.url), 'utf8');
  assert.match(attention, /component="ul"\s+sx=\{\{ \.\.\.dashboardSlideDownSx/);
  assert.match(source, /key=\{property\.id\}\s+style=\{\{ '--dashboard-deal-delay': dashboardEntranceDelay\(index\) \}\}\s+sx=\{\{\s+\.\.\.dashboardSlideDownSx/);
  assert.doesNotMatch(source, /key=\{(?:index|Math\.random|Date\.now)/);
});

test('landlord sidebar property disclosure buttons use the same staggered entrance as dashboard rows', () => {
  const source = readFileSync(new URL('../../../layout/Dashboard/LandlordSidebar.jsx', import.meta.url), 'utf8');
  assert.match(source, /properties\.map\(\(property, index\) =>/);

  const propertyButton = source.match(/<Box component="li" key=\{property\.id\}[^\n]*\n\s*<ListItemButton component="button"[\s\S]*?<Box component="img"/)?.[0];
  assert.ok(propertyButton, 'Expected a sidebar disclosure inside a row keyed by property ID');
  assert.match(propertyButton, /'--dashboard-deal-delay': dashboardEntranceDelay\(index\)/);
  assert.match(propertyButton, /\.\.\.dashboardSlideDownSx/);
});

test('recent activity rows use the same staggered entrance as property rows', () => {
  const source = readFileSync(new URL('./OwnerHomeSidebar.jsx', import.meta.url), 'utf8');
  const row = source.match(/<Box\s+component="li"\s+key=\{getActivityKey\(item, index\)\}[\s\S]*?<Box\s+aria-hidden/)?.[0];
  assert.ok(row, 'Expected a list item keyed by activity');
  assert.match(row, /'--dashboard-deal-delay': dashboardEntranceDelay\(index\)/);
  assert.match(row, /\.\.\.dashboardSlideDownSx/);
  assert.match(row, /\.\.\.dashboardSidebarItemSx/);
  assert.equal(dashboardSidebarItemSx.bgcolor, 'background.paper');
  assert.equal(dashboardSidebarItemSx.border, '1px solid');
  assert.equal(dashboardSidebarItemSx.borderBottomWidth, 0);
  assert.deepEqual(dashboardSidebarItemSx['&:first-child'], { borderTopLeftRadius: '2px', borderTopRightRadius: '2px' });
  assert.deepEqual(dashboardSidebarItemSx['&:last-child'], { borderBottomWidth: 1, borderBottomLeftRadius: '2px', borderBottomRightRadius: '2px' });
});

test('quick actions share the recent activity row spacing and corners', () => {
  const actions = readFileSync(new URL('./OwnerQuickActions.jsx', import.meta.url), 'utf8');
  assert.match(actions, /component="li"[^>]*sx=\{dashboardSidebarItemSx\}/);
  assert.match(actions, /\.\.\.dashboardSidebarRowSx/);
  assert.doesNotMatch(actions, /minHeight:/);
  assert.equal(dashboardSidebarRowSx.py, 1);
  assert.equal(dashboardSidebarRowSx.borderRadius, 'inherit');
});

test('recent activity shows a compact title and right-aligned time without an actor or icon fill', () => {
  const source = readFileSync(new URL('./OwnerHomeSidebar.jsx', import.meta.url), 'utf8');
  assert.match(source, /textAlign: 'right'[^\n]*>\s*\{formatRelativeTime\(item.createdAt, now\)\}/);
  assert.doesNotMatch(source, /performedByName/);
  const icon = source.match(/<Box\s+aria-hidden="true"[\s\S]*?<AppIcon name="activity"/)?.[0];
  assert.ok(icon);
  assert.doesNotMatch(icon, /\b(?:bgcolor|background\w*):/);
});

test('property and activity rows link their full content', () => {
  const home = readFileSync(new URL('./OwnerTodayHome.jsx', import.meta.url), 'utf8');
  const sidebar = readFileSync(new URL('./OwnerHomeSidebar.jsx', import.meta.url), 'utf8');
  assert.match(home, /<Box\s+component=\{RouterLink\}\s+to=\{property\.href\}\s+key=\{property\.id\}[^>]*\.\.\.dashboardRowLinkSx/);
  assert.match(sidebar, /<Link\s+component=\{RouterLink\}\s+to=\{getActivityDestination\(item\)[\s\S]*?sx=\{dashboardSidebarRowSx\}[\s\S]*?<AppIcon name="activity"[\s\S]*?formatRelativeTime\(item.createdAt, now\)[\s\S]*?<\/Link>/);
});

test('property and sidebar rows share the lift and glow even when pointer capability queries report no hover', () => {
  const home = readFileSync(new URL('./OwnerTodayHome.jsx', import.meta.url), 'utf8');
  const hover = dashboardRowLiftSx['&:hover::before'];
  const motion = dashboardRowLiftSx['@media (prefers-reduced-motion: no-preference)'];
  assert.match(home, /\.\.\.dashboardRaisedRowSx,\s*\.\.\.dashboardRowLiftSx/);
  assert.equal(dashboardRaisedRowSx['&:hover'].zIndex, 1);
  assert.equal(dashboardSidebarItemSx['&:hover'], dashboardRaisedRowSx['&:hover']);
  assert.equal(dashboardSidebarRowSx['&:hover::before'], hover);
  assert.match(hover.boxShadow({ palette: { success: { main: '#41a541' } } }), /0 0 14px 2px rgba\(65, 165, 65, 0\.38\)/);
  assert.equal(hover.translate, undefined);
  assert.equal(motion['&:hover::before, &:hover > *'].translate, '0 -3px');
  assert.equal(dashboardRowLiftSx['&::before'].pointerEvents, 'none');
});

test('hover lifts the content without moving or shadowing the row edges', () => {
  const motion = dashboardRowHoverSx['@media (hover: hover) and (prefers-reduced-motion: no-preference)'];
  assert.equal(motion['&:hover > *']?.translate, '0 -2px');
  assert.equal(motion['&:hover']?.translate, undefined);
  assert.equal(motion['&:hover']?.boxShadow, undefined);
});

test('the animated property and activity lists have transparent containers', () => {
  const home = readFileSync(new URL('./OwnerTodayHome.jsx', import.meta.url), 'utf8');
  const sidebar = readFileSync(new URL('./OwnerHomeSidebar.jsx', import.meta.url), 'utf8');
  assert.match(home, /style=\{\{ \.\.\.tableStyles\.container, backgroundColor: 'transparent' \}\}>/);
  assert.match(sidebar, /component="ul" sx=\{\{ m: 0, p: 0, listStyle: 'none' \}\}/);
});

test('the animated attention list has no background fill', () => {
  const source = readFileSync(new URL('./OwnerNeedsAttention.jsx', import.meta.url), 'utf8');
  const list = source.match(/component="ul"\s+sx=\{\{(.*?)\}\}/)?.[1];
  assert.ok(list, 'Expected a list for attention items');
  assert.doesNotMatch(list, /\b(?:bgcolor|background\w*):/);
});
