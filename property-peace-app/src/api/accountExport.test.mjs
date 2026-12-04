import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { runInNewContext } from 'node:vm';
import { transformSync } from 'esbuild';

const clientSource = await readFile(new URL('./accountExport.js', import.meta.url), 'utf8');
const settingsSource = await readFile(new URL('../sections/landlord/settings/GeneralSettings.jsx', import.meta.url), 'utf8');
const client = transformSync(clientSource, { format: 'cjs' }).code;
const settings = transformSync(settingsSource, { format: 'cjs', loader: 'jsx', jsxFactory: 'element' }).code;

function loadModule(code, dependencies, globals = {}) {
  const module = { exports: {} };
  runInNewContext(code, { module, require: (name) => dependencies[name], ...globals });
  return module.exports;
}

function* elements(node) {
  if (Array.isArray(node)) {
    for (const child of node) yield* elements(child);
  } else if (node?.children) {
    yield node;
    yield* elements(node.children);
  }
}

function renderSettings(request) {
  const downloads = [];
  const messages = [];
  const urls = [];
  const link = { click: () => downloads.push(link.download), remove: () => urls.push('removed') };
  const api = loadModule(client, { 'utils/axios': { get: request } }, {
    URL: {
      createObjectURL: (blob) => { urls.push(blob); return 'blob:export'; },
      revokeObjectURL: (url) => urls.push(url)
    },
    document: { createElement: () => link, body: { appendChild: () => {} } }
  });
  const state = [];
  let cursor = 0;
  const componentNames = new Proxy({}, { get: (_, name) => name });
  const { default: GeneralSettings } = loadModule(settings, {
    react: {
      useEffect: () => {},
      useState(initialValue) {
        const index = cursor++;
        if (!(index in state)) state[index] = initialValue;
        return [state[index], (value) => { state[index] = value; }];
      }
    },
    '@mui/material': componentNames,
    '@ant-design/icons': componentNames,
    'hooks/useConfig': () => ({ i18n: 'en' }),
    'react-redux': { useDispatch: () => () => {}, useSelector: () => null },
    'store/user/user.action': {},
    'store/user/user.selector': {},
    'api/snackbar': { openSnackbar: (message) => messages.push(message) },
    'api/accountExport': api,
    'utils/browserTimezone': { buildTimezoneOptions: () => [], getBrowserTimezone: () => 'UTC' }
  }, { element: (type, props, ...children) => ({ type, props, children }) });

  function render() {
    cursor = 0;
    const tree = [...elements(GeneralSettings())];
    return {
      button: tree.find((node) => node.type === 'Button'),
      select: tree.find((node) => node.type === 'Select' && node.props.label === 'Export Format')
    };
  }
  return { render, downloads, messages, urls };
}

test('clicking Export Data requests the selected file, disables the button while waiting, and reports the download', async () => {
  let finishRequest;
  const request = new Promise((resolve) => { finishRequest = resolve; });
  const view = renderSettings((url, { params, responseType }) => {
    assert.equal(url, '/api/account-export');
    assert.equal(params.format, 'excel');
    assert.equal(responseType, 'blob');
    return request;
  });

  const { select } = view.render();
  assert.equal(select.props.value, 'csv');
  select.props.onChange({ target: { value: 'excel' } });
  const exporting = view.render().button.props.onClick();
  assert.equal(view.render().button.props.disabled, true);
  assert.deepEqual(view.downloads, []);

  const blob = new Blob(['workbook']);
  finishRequest({ data: blob });
  await exporting;

  assert.equal(view.render().button.props.disabled, false);
  assert.deepEqual(view.downloads, ['property-peace-export.xlsx']);
  assert.deepEqual(view.urls, [blob, 'removed', 'blob:export']);
  assert.equal(view.messages[0].alert.color, 'success');
});

test('a failed export shows a permission error and allows retry without downloading a file', async () => {
  const view = renderSettings(async () => { throw { status: 403 }; });

  await view.render().button.props.onClick();

  assert.deepEqual(view.downloads, []);
  assert.equal(view.messages[0].alert.color, 'error');
  assert.match(view.messages[0].message, /owner or manager access/i);
  assert.equal(view.render().button.props.disabled, false);
});
