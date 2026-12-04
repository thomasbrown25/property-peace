import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { createServer } from 'node:http';
import test from 'node:test';
import { promisify } from 'node:util';

const workflow = readFileSync(new URL('../workflows/property-peace-api-migrate.yml', import.meta.url), 'utf8');
const triggerRequest = workflow.match(/^[ \t]+\$trigger = Invoke-WebRequest `\r?\n[\s\S]*?(?=^[ \t]+\$runLocation =)/m)?.[0];

test('PowerShell triggers the migration WebJob with an authenticated automation JSON POST', async (t) => {
  assert.ok(triggerRequest, 'The workflow must send a WebJob trigger request');
  const requests = [];
  const server = createServer((request, response) => {
    let body = '';
    request.setEncoding('utf8');
    request.on('data', (chunk) => { body += chunk; });
    request.on('end', () => {
      requests.push({ method: request.method, path: request.url, headers: request.headers, body });
      response.writeHead(202, { Location: '/api/triggeredwebjobs/property-peace-migrate/history/test-run' }).end();
    });
  });

  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  });
  t.after(() => {
    server.closeAllConnections();
    server.close();
  });

  const script = [
    "$ErrorActionPreference = 'Stop'",
    `$scmBase = 'http://127.0.0.1:${server.address().port}'`,
    "$jobName = 'property-peace-migrate'",
    "$headers = @{ Authorization = 'Basic fixture' }",
    triggerRequest,
    'Write-Output $trigger.StatusCode'
  ].join('\n');
  const { stdout } = await promisify(execFile)('pwsh', ['-NoProfile', '-NonInteractive', '-Command', script], { timeout: 15000 });

  assert.equal(stdout.trim(), '202');
  assert.equal(requests.length, 1);
  const [request] = requests;
  assert.equal(request.method, 'POST');
  assert.equal(request.path, '/api/triggeredwebjobs/property-peace-migrate/run');
  assert.equal(request.headers.authorization, 'Basic fixture');
  assert.doesNotMatch(request.headers['user-agent'] ?? '', /^Mozilla\//i);
  assert.equal(request.headers['content-type']?.split(';')[0], 'application/json');
  assert.deepEqual(JSON.parse(request.body), {});
});
