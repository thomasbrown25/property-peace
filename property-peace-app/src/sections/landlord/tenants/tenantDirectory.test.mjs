import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import test from 'node:test';
import { transformSync } from 'esbuild';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { Provider } from 'react-redux';
import { MemoryRouter } from 'react-router-dom';
import { configureStore } from '@reduxjs/toolkit';
import { paginateTenants } from './tenantPagination.mjs';

const directoryUrl = new URL('./TenantsContent.jsx', import.meta.url);
const require = createRequire(directoryUrl);
const emptyComponent = () => null;
const dependencies = {
  '@ant-design/icons': {
    DownOutlined: emptyComponent,
    PlusOutlined: emptyComponent,
    SearchOutlined: emptyComponent,
    UserOutlined: emptyComponent
  },
  'utils/propertyType': {},
  'components/headers/ManagementPageHeader': emptyComponent,
  'components/headers/managementPageHeaderStyles': {},
  'components/tenant/TenantAvatar': emptyComponent,
  'components/drawers/TenantEditDrawer': emptyComponent,
  'components/drawers/AddToLeaseDrawer': emptyComponent,
  'components/dialogs/ConfirmationDialog': emptyComponent,
  'components/import/CsvImportButtons': { TenantCsvImportButton: emptyComponent },
  api: {},
  'api/snackbar': {},
  'hooks/useFetchTenants': () => ({ isLoading: false }),
  'contexts/DrawerContext': { useDrawer: () => ({}) },
  'contexts/DashboardLoadingContext': { useDashboardLoading: () => ({ setTenantsLoading() {} }) },
  'store/tenant/tenant.selector': { selectTenants: (state) => state.tenant.tenants },
  'store/tenant/tenant.action': {},
  'utils/formatters': {},
  'utils/renterWorkspace': {},
  './tenantPagination.mjs': { paginateTenants }
};

test('the tenant directory renders its add-tenant prompt when the tenant list is empty', () => {
  const { code } = transformSync(readFileSync(directoryUrl, 'utf8'), { loader: 'jsx', jsx: 'automatic', format: 'cjs' });
  const module = { exports: {} };
  const loadDependency = (name) => (Object.hasOwn(dependencies, name) ? dependencies[name] : require(name));
  new Function('module', 'require', code)(module, loadDependency);
  const store = configureStore({ reducer: { tenant: (state = { tenants: [] }) => state } });
  const html = renderToStaticMarkup(
    createElement(Provider, { store }, createElement(MemoryRouter, null, createElement(module.exports.default)))
  );

  assert.match(html, /Add your first tenant/);
  assert.match(html, /<button\b[^>]*>.*Add tenant<\/button>/);
});
