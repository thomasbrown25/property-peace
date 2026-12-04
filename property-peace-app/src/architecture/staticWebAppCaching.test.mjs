import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

for (const configName of ['staticwebapp.config.json', 'staticwebapp.config.dev.json']) {
  test(`${configName} keeps HTML served by navigation fallback out of the cache`, () => {
    const config = JSON.parse(readFileSync(new URL(`../../${configName}`, import.meta.url), 'utf8'));

    assert.equal(config.navigationFallback.rewrite, '/index.html');
    assert.match(config.globalHeaders['Cache-Control'] ?? '', /\bno-store\b/);
  });

  test(`${configName} lets hashed JavaScript stay cached`, () => {
    const config = JSON.parse(readFileSync(new URL(`../../${configName}`, import.meta.url), 'utf8'));
    const scripts = config.routes.find(({ route }) => route === '/js/*');

    assert.match(scripts?.headers?.['Cache-Control'] ?? '', /\bimmutable\b/);
  });
}
