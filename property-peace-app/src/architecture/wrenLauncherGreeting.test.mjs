import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import assert from 'node:assert/strict';

const mascot = readFileSync(new URL('../components/FloatingWren.jsx', import.meta.url), 'utf8');
const launcher = readFileSync(new URL('../layout/Dashboard/WrenLauncher.jsx', import.meta.url), 'utf8');

test('the Wren launcher bounces before waving', () => {
  const bounce = launcher.match(/\[data-wren-figure\]': \{ animation: `\$\{bounce\} (\d+)ms/);
  const wave = launcher.match(/\[data-wren-wing\]': \{ animation: `\$\{wave\} \d+ms ease-in-out (\d+)ms/);

  assert.ok(bounce && wave, 'expected separate bounce and wing animations');
  assert.equal(wave[1], bounce[1], 'the wing starts after both bounces');
  assert.match(mascot, /placement === 'launcher'/);
  assert.match(mascot, /src=\{wrenShoulderFill\}[\s\S]*?clipPath: shoulderFillMask/);
  assert.match(mascot, /data-wren-wing="true"[\s\S]*?clipPath: wingMask, transformOrigin: '46% 54%'/);
  assert.match(launcher, /:is\(\[data-wren-hovered\], :focus-visible\)/);
});

test('mouse and pen hover can trigger the greeting regardless of the primary input mode', () => {
  assert.match(launcher, /onPointerEnter=\{\(event\) => \{\s*if \(event.pointerType !== 'touch'\) setPointerHovered\(true\)/);
  assert.match(launcher, /onPointerLeave=\{\(\) => setPointerHovered\(false\)\}/);
  assert.doesNotMatch(launcher, /\((?:any-)?hover: hover\)/);
});

test('the Wren launcher greeting respects reduced-motion preferences', () => {
  assert.match(launcher, /@media \(prefers-reduced-motion: no-preference\)/);
  assert.match(mascot, /@media \(prefers-reduced-motion: reduce\)/);
  assert.match(mascot, /animation: 'none !important'/);
});

test('opening and minimizing Wren share an accessible size and position transition', () => {
  const duration = Number(launcher.match(/const dockMotionDuration = (\d+)/)?.[1]);
  assert.ok(duration >= 550 && duration <= 700);
  assert.match(launcher, /const minimize = \(\) => \{\s*setPosition\(null\);\s*savePosition\(null\);\s*setDockMotion\('closing'\);\s*closeDock\(\)/);
  assert.match(launcher, /if \(panelOpen\) minimize\(\);\s*else \{\s*setDockMotion\('opening'\);\s*openDock\(\)/);
  assert.match(launcher, /aria-label="Minimize Wren"[^\n]+onClick=\{minimize\}/);
  assert.match(launcher, /event\.key === 'Escape' && !event\.defaultPrevented\) minimize\(\)/);
  assert.match(launcher, /\.\.\.\(launcherPosition \?\? homePosition\)/);
  assert.match(launcher, /'@media \(prefers-reduced-motion: no-preference\)': \{ transition: `left \$\{dockMotionTiming\}, top \$\{dockMotionTiming\}`/);
  assert.match(launcher, /'& \[data-wren-stage\]': \{ transition: `width \$\{dockMotionTiming\}, height \$\{dockMotionTiming\}`/);
  assert.match(launcher, /Math\.hypot\(dx, dy\) < 5\) return;\s*if \(dockMotion\) setDockMotion\(null\)/);
  assert.match(mascot, /data-wren-stage/);
});
