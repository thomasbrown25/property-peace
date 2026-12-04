import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import test from 'node:test';
import { transformSync } from 'esbuild';

const require = createRequire(import.meta.url);
const source = readFileSync(new URL('./Loadable.jsx', import.meta.url), 'utf8');
const { code } = transformSync(source, { loader: 'jsx', jsx: 'automatic', format: 'cjs' });
const Loader = () => null;
const FriendlyLoadError = () => null;

function createBrowser() {
  return {
    history: {
      state: { idx: 2, key: 'maintenance', usr: { from: '/landlord/dashboard' } },
      replaceState(state) { this.state = state; }
    },
    location: {
      reloads: 0,
      reload() { this.reloads += 1; }
    }
  };
}

function renderAfterRouteError(browser, error) {
  const module = { exports: {} };
  const importComponent = (name) => {
    if (name === './Loader') return Loader;
    if (name === './FriendlyLoadError') return FriendlyLoadError;
    return require(name);
  };
  new Function('module', 'require', 'window', 'console', code)(module, importComponent, browser, { error() {} });
  const wrapRoute = module.exports.default;
  const element = wrapRoute(() => null)({});
  const Boundary = element.type;
  const boundary = new Boundary(element.props);
  boundary.setState = (update) => Object.assign(boundary.state, typeof update === 'function' ? update(boundary.state) : update);
  boundary.setState(Boundary.getDerivedStateFromError(error));
  boundary.componentDidCatch(error, { componentStack: '' });
  return boundary.render();
}

test('a first-visit route module failure reloads while showing the loader and preserves router history', () => {
  const browser = createBrowser();
  const routerState = browser.history.state;
  const error = new TypeError('Failed to fetch dynamically imported module: https://example.test/js/maintenances-abcd.js');

  assert.equal(renderAfterRouteError(browser, error).type, Loader);
  assert.equal(browser.location.reloads, 1);
  for (const key of Object.keys(routerState)) assert.deepEqual(browser.history.state[key], routerState[key]);
});

test('a missing route stylesheet gets one automatic reload before falling back to manual retry', () => {
  const browser = createBrowser();
  const error = new Error('Unable to preload CSS for /css/maintenances-abcd.css');

  assert.equal(renderAfterRouteError(browser, error).type, Loader);
  const fallback = renderAfterRouteError(browser, error);
  assert.equal(fallback.type, FriendlyLoadError);
  assert.equal(browser.location.reloads, 1);

  fallback.props.onRetry();
  assert.equal(browser.location.reloads, 2);
});

test('a route render error shows manual retry without reloading the page', () => {
  const browser = createBrowser();
  const error = new TypeError("Cannot read properties of undefined (reading 'status')");

  assert.equal(renderAfterRouteError(browser, error).type, FriendlyLoadError);
  assert.equal(browser.location.reloads, 0);
});

test('a route load failure shows manual retry when the browser cannot record the automatic attempt', () => {
  const browser = createBrowser();
  browser.history.replaceState = () => { throw new Error('History is unavailable'); };
  const error = new TypeError('Importing a module script failed.');

  assert.equal(renderAfterRouteError(browser, error).type, FriendlyLoadError);
  assert.equal(browser.location.reloads, 0);
});
