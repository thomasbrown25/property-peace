import assert from 'node:assert/strict';
import { access, readFile, readdir } from 'node:fs/promises';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

import pages from '../menu-items/pages.js';

const srcRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const source = (relativePath) => readFile(path.join(srcRoot, relativePath), 'utf8');
const listFiles = async (directory) => {
  const entries = await readdir(directory, { withFileTypes: true });
  const nested = await Promise.all(entries.map((entry) => {
    const entryPath = path.join(directory, entry.name);
    return entry.isDirectory() ? listFiles(entryPath) : [entryPath];
  }));
  return nested.flat();
};
const SOURCE_FILE_PATTERN = /\.(?:[cm]?[jt]sx?)$/i;
const TEST_OR_FIXTURE_PATH_PATTERN = /(?:^|[\\/])(?:__tests__|__fixtures__|tests?|fixtures?)(?:[\\/]|$)/i;
const TEST_FILE_PATTERN = /\.(?:test|spec)\.[cm]?[jt]sx?$/i;
const retiredMoneyCenterPath = path.join(srcRoot, 'components/money-center/MoneyCenter');
const RETIRED_MONEY_CENTER_REFERENCE_PATTERN = /(?:^|\/)money-center\/MoneyCenter(?:\.[cm]?[jt]sx?)?$/;
const withoutModuleExtension = (value) => value.replace(/\.[cm]?[jt]sx?$/i, '');
const isProductionSourceFile = (filePath) => (
  SOURCE_FILE_PATTERN.test(filePath)
  && !TEST_OR_FIXTURE_PATH_PATTERN.test(path.relative(srcRoot, filePath))
  && !TEST_FILE_PATTERN.test(filePath)
);
const referencesRetiredMoneyCenter = (filePath, fileSource) => {
  const references = fileSource.matchAll(/['"`]([^'"`\r\n]+)['"`]/g);
  for (const [, reference] of references) {
    const normalizedReference = reference.replaceAll('\\', '/');
    if (RETIRED_MONEY_CENTER_REFERENCE_PATTERN.test(normalizedReference)) return true;
    if (normalizedReference.startsWith('.')) {
      const resolvedReference = withoutModuleExtension(path.resolve(path.dirname(filePath), reference));
      if (resolvedReference === retiredMoneyCenterPath) return true;
    }
  }
  return false;
};

test('dashboard rent reminder routes to leases and does not restore the legacy mutation drawer', async () => {
  const dashboardOverview = await source('pages/landlord/dashboard-overview.jsx');
  const organizationApi = await source('api/organization.js');
  const sharedOrganizationApi = await readFile(path.resolve(srcRoot, '../../shared/api/organization.js'), 'utf8');

  assert.doesNotMatch(dashboardOverview, /SendRentReminderDrawer|rentReminderOpen|setRentReminderOpen/);
  assert.match(dashboardOverview, /label: 'Leases'/);
  assert.match(dashboardOverview, /onClick: \(\) => navigate\('\/landlord\/leases'\)/);
  assert.doesNotMatch(organizationApi, /updateAgentSettings|agent-settings/);
  assert.doesNotMatch(sharedOrganizationApi, /updateAgentSettings|agent-settings/);
  await assert.rejects(access(path.join(srcRoot, 'components/drawers/SendRentReminderDrawer.jsx')), (error) => error?.code === 'ENOENT');
});

test('landlord settings does not expose or retain the legacy AI Summary surface', async () => {
  const settings = await source('pages/landlord/settings.jsx');

  assert.doesNotMatch(settings, /AISummarySettings|AI Summary|aisummary/);
  await assert.rejects(access(path.join(srcRoot, 'sections/landlord/settings/AISummarySettings.jsx')), (error) => error?.code === 'ENOENT');
});

test('maintenance header uses the canonical request workflow rather than the retired agent route', async () => {
  const maintenances = await source('pages/landlord/maintenances.jsx');

  assert.doesNotMatch(maintenances, /\/landlord\/ai-center\/maintenance-agent|Agent settings/);
  assert.match(maintenances, /onClick=\{\(\) => drawer\.openMaintenanceAddDrawer\(\)\}[^>]*>New request<\/Button>/);
});

test('collection history copy remains available and its breadcrumb returns to leases', async () => {
  const history = await source('pages/landlord/collections-history.jsx');

  assert.doesNotMatch(history, /Collections Agent|\/landlord\/ai-center\/collections-agent|Run the/);
  assert.match(history, /\{ label: 'Leases', path: '\/landlord\/leases' \}/);
  assert.match(history, />Rent Collection History<\/Typography>/);
  assert.match(history, /Rent follow-up and collection activity across your leases\./);
  assert.match(history, /Rent collection activity will appear here as follow-ups are recorded\./);
});

test('landlord finance lists consolidate into one Accounting workspace', async () => {
  const routes = await source('routes/MainRoutes.jsx');
  const destinations = pages.flatMap(({ children = [] }) => children);
  const accounting = pages.find(({ id }) => id === 'group-accounting');

  assert.match(routes, /import\('pages\/landlord\/finances'\)/);
  assert.doesNotMatch(routes, /import\('pages\/landlord\/(expenses|payments|ledger|money-activity|rent-collection(?:-single)?)'\)/);
  assert.match(routes, /function LegacyRentCollectionRedirect\(\)/);
  assert.match(routes, /leaseId \? `\/landlord\/leases\/\$\{leaseId\}` : '\/landlord\/leases'/);
  assert.equal(
    destinations.some(({ id }) => id === 'money-center'),
    false
  );
  assert.deepEqual(
    accounting?.children.map(({ title }) => title),
    ['Online Payments', 'Finances', 'Tax Center', 'Reports']
  );
  assert.equal(accounting?.children.find(({ id }) => id === 'online-payments')?.url, '/landlord/settings?tab=payments');
});

test('retired MoneyCenter reference detection covers aliases and relative paths without scanning tests or fixtures', () => {
  const importCases = [
    [path.join(srcRoot, 'pages/example.jsx'), "import MoneyCenter from 'components/money-center/MoneyCenter';"],
    [path.join(srcRoot, 'components/money-center/index.js'), "export { default } from './MoneyCenter';"],
    [path.join(srcRoot, 'pages/landlord/example.jsx'), "const load = () => import('../../components/money-center/MoneyCenter.jsx');"]
  ];

  for (const [filePath, fileSource] of importCases) {
    assert.equal(referencesRetiredMoneyCenter(filePath, fileSource), true, fileSource);
  }
  const adjacentModuleCases = [
    [
      path.join(srcRoot, 'components/money-center/Summary.jsx'),
      "import MoneyCenterSummary from './MoneyCenterSummary';"
    ],
    [
      path.join(srcRoot, 'pages/example.jsx'),
      "import MoneyCenterSummary from 'components/money-center/MoneyCenterSummary';"
    ],
    [
      path.join(srcRoot, 'pages/example.jsx'),
      "import MoneyCenterCard from 'components/money-center/MoneyCenterCard.jsx';"
    ]
  ];

  for (const [filePath, fileSource] of adjacentModuleCases) {
    assert.equal(referencesRetiredMoneyCenter(filePath, fileSource), false, fileSource);
  }
  assert.equal(isProductionSourceFile(path.join(srcRoot, 'pages/example.test.mjs')), false);
  assert.equal(isProductionSourceFile(path.join(srcRoot, '__fixtures__/money-center.jsx')), false);
  assert.equal(isProductionSourceFile(path.join(srcRoot, 'pages/example.jsx')), true);
});

test('retired standalone finance modules are absent and no production source references MoneyCenter', async () => {
  const retiredModules = [
    'pages/landlord/expenses.jsx',
    'pages/landlord/payments.jsx',
    'pages/landlord/ledger.jsx',
    'pages/landlord/money-activity.jsx',
    'components/money-center/MoneyCenter.jsx'
  ];

  await Promise.all(retiredModules.map((relativePath) => (
    assert.rejects(
      access(path.join(srcRoot, relativePath)),
      (error) => error?.code === 'ENOENT',
      `${relativePath} must be retired`
    )
  )));

  const productionFiles = (await listFiles(srcRoot)).filter(isProductionSourceFile);
  const moneyCenterReferences = [];
  for (const filePath of productionFiles) {
    const fileSource = await readFile(filePath, 'utf8');
    if (referencesRetiredMoneyCenter(filePath, fileSource)) {
      moneyCenterReferences.push(path.relative(srcRoot, filePath));
    }
  }

  assert.deepEqual(moneyCenterReferences, []);
});

test('Wren starter prompts and composer fail closed when the runtime is unavailable', async () => {
  const aiCenter = await source('pages/landlord/ai-center.jsx');
  const session = await source('contexts/WrenConversationContext.jsx');

  assert.doesNotMatch(aiCenter, /settings\?tab=aiSummary|Wren settings/);
  assert.doesNotMatch(aiCenter, /Property Peace data reviewed/);
  assert.match(session, /const permanentlyUnavailable = !aiRuntimeReady \|\| !wrenReadiness\.canInvoke \|\| chatArchived/);
  assert.match(session, /const chatUnavailable = permanentlyUnavailable \|\| conversationLoading \|\| routeSelectionPending/);
  assert.match(session, /const chatSendBlocked = chatUnavailable \|\| thinking/);
  assert.match(session, /if \(streamAbortRef\.current \|\| conversationLoading \|\| routeSelectionPending\) \{\s+return voiceMode \? \{ deferred: true/);
  assert.match(session, /if \(chatUnavailable\) return voiceMode \?/);
  assert.match(session, /useWrenVoice\(\{\s+enabled: !permanentlyUnavailable && !summaryLoading/);
  assert.match(aiCenter, /disabled=\{chatSendBlocked\}\s+onClick=\{\(\) => handleSend\(starter\.prompt\)\}/);
  assert.match(aiCenter, /disabled=\{!aiRuntimeReady \|\| !wrenReadiness\.canInvoke \|\| summaryLoading \|\| conversationLoading/);
  assert.match(aiCenter, /disabled=\{chatSendBlocked \|\| !input\.trim\(\)\}/);
});

test('dismissing a Wren payment preview explicitly cancels its server-side draft', async () => {
  const [context, drawer] = await Promise.all([
    source('contexts/WrenConversationContext.jsx'),
    source('components/drawers/RecordPaymentDrawer.jsx')
  ]);

  assert.match(context, /const dismissPaymentReview = async \(\) => \{[\s\S]*conversationIdRef\.current[\s\S]*handleSend\('cancel this payment', \{ cancelPaymentDraft: true \}\)/);
  assert.match(context, /else if \(cancelPaymentDraft \|\| drawer\.paymentAddInitialSelection\?\.wrenPayment\) \{\s*drawer\.closePaymentAddDrawer\(\)/);
  assert.match(context, /if \(voiceMode \|\| cancelPaymentDraft\) return failure;/);
  assert.match(context, /onDismiss: dismissPaymentReview/);
  assert.match(drawer, /const dismiss = async \(\) => \{[\s\S]*payment\.onDismiss[\s\S]*setMessage\(await payment\.onDismiss\(\)/);
  assert.match(drawer, /<ThemeAdaptiveDrawer open=\{open\} onClose=\{dismiss\}/);
  assert.match(drawer, /aria-label="Close" onClick=\{dismiss\}/);
});

test('Wren sidebar quick questions send the same prompts as the welcome screen', async () => {
  const aiCenter = await source('pages/landlord/ai-center.jsx');
  const quickQuestions = aiCenter.split('Quick questions')[1]?.split('</Stack>')[0] ?? '';

  assert.doesNotMatch(aiCenter, /Built-in tools|Tool shortcuts|Activity history|\/landlord\/ai-center\/collections-history/);
  assert.match(quickQuestions, /STARTER_PROMPTS\.map/);
  assert.match(quickQuestions, /disabled=\{chatSendBlocked\}/);
  assert.match(quickQuestions, /onClick=\{\(\) => handleSend\(starter\.prompt\)\}/);
  assert.match(quickQuestions, /\{starter\.prompt\}/);
});

test('Wren refreshes the sidebar after new chats and resolved drafts', async () => {
  const [session, conversations] = await Promise.all([
    source('contexts/WrenConversationContext.jsx'),
    source('hooks/useWrenConversations.js')
  ]);

  assert.match(session, /The server owns both presentation de-duplication and timestamps/);
  assert.match(session, /void mutateConversations\(\);/);
  assert.match(session, /status\.toLowerCase\(\) !== 'pending'\) void mutateConversations\(\(current\) => current, \{ revalidate: true \}\)/);
  assert.match(conversations, /if \(update === undefined\) return mutateCache\(key\);/);
  assert.match(conversations, /normalizeWrenConversationList/);
});

test('Wren property scope is attached to the composer and opens a searchable menu above it', async () => {
  const aiCenter = await source('pages/landlord/ai-center.jsx');
  const sidebar = await source('layout/Dashboard/LandlordSidebar.jsx');
  const launcher = await source('layout/Dashboard/WrenLauncher.jsx');
  const session = await source('contexts/WrenConversationContext.jsx');

  assert.doesNotMatch(aiCenter, /Wren AI workspace|Workspace details/);
  assert.match(aiCenter, /aria-label=\{`Chat property scope: \$\{chatScopeLabel\}`\}/);
  assert.match(aiCenter, /Latest answer used \{selectedScopeLabel\}/);
  assert.match(aiCenter, /placeholder="Search properties"/);
  assert.match(aiCenter, /availableProperties\.length >= 2[\s\S]*?>\s*All properties\s*<\/Button>/);
  assert.match(aiCenter, /const handleSelectPropertyScope = \(propertyId = null\) => \{\s*closePropertyMenu\(\);\s*void switchConversationScope\(propertyId\);/);
  assert.doesNotMatch(aiCenter, /const handleSelectPropertyScope = \(propertyId = null\) => \{\s*closePropertyMenu\(\);\s*startNewConversation\(propertyId\);/);
  assert.match(aiCenter, /anchorOrigin=\{\{ vertical: 'top', horizontal: 'left' \}\}/);
  assert.match(aiCenter, /transformOrigin=\{\{ vertical: 'bottom', horizontal: 'left' \}\}/);
  assert.match(sidebar, /const newChatPath = '\/landlord\/ai-center\?new=1'/);
  assert.match(launcher, /aria-label="New Wren chat"[^\n]*onClick=\{\(\) => startNewConversation\(\)\}/);
  assert.match(session, /initialSelectionPendingRef\.current = aiScopeEligible && !routeSelectionKey && !pagePropertyId/);
  assert.match(session, /const contextPropertyId = pagePropertyId/);
  assert.match(session, /propertyId: conversationId == null \? selectedPropertyId : null,\s+contextPropertyId,\s+confirmedContextPropertyId,/);
  assert.match(session, /const responseScope = readWrenResponseScope\(response\)/);
  assert.match(session, /const switchConversationScope = async \(propertyId = null\) => \{[\s\S]*?getWrenScopeSwitch[\s\S]*?handleSend\(switchRequest\.prompt\)/);
  assert.match(session, /const switchingScope = isWrenScopeSwitchCommand\(incomingPrompt\)[\s\S]*?if \(!cancelPaymentDraft && !switchingScope && propertyChoice/);
  assert.match(session, /setResponseScopePropertyId\(responseScope\.propertyId\)/);
  assert.match(session, /const draftsDiscarded = Boolean\(readField\(response, 'draftsDiscarded', 'DraftsDiscarded'\)\)/);
  assert.match(session, /draftsDiscarded && message\.pendingConfirmation\?\.status\?\.toLowerCase\(\) === 'pending'/);
});

test('starting a new popup chat shows and speaks the same assistant greeting', async () => {
  const session = await source('contexts/WrenConversationContext.jsx');
  const startNewChat = session.slice(session.indexOf('const startNewConversation'), session.indexOf('const openDock'));

  assert.match(startNewChat, /clearConversation\(\{ propertyId, forceNewConversation: true \}\);\s+const greeting = getWrenNewChatGreeting\(user\);/);
  assert.match(startNewChat, /setMessages\(\[\{[^\n]+role: 'assistant', content: greeting \}\]\)/);
  assert.match(startNewChat, /voice\.speakGreeting\(greeting\)/);
});

test('Wren follows the current landlord maintenance detail and refreshes the affected workspace after confirmation', async () => {
  const [session, maintenanceDetail, maintenanceList] = await Promise.all([
    source('contexts/WrenConversationContext.jsx'),
    source('pages/landlord/maintenance.jsx'),
    source('pages/landlord/maintenances.jsx')
  ]);
  assert.match(session, /matchPath\('\/landlord\/maintenance\/:maintenanceId', location\.pathname\)\?\.params\.maintenanceId/);
  assert.match(session, /initialSelectionPendingRef\.current = aiScopeEligible && !routeSelectionKey && !pagePropertyId && !pageMaintenanceRequestId/);
  assert.match(session, /scopeKey: JSON\.stringify\(\[aiScope\.scopeKey, selectedPropertyId, contextPropertyId, confirmedContextPropertyId,\s+propertyContextChoiceMessageId, pageMaintenanceRequestId, pageChecklistId, pageLeaseId, pageListingId, pageHandoffId,\s+conversationId == null && forceNewConversationRef\.current\]\)/);
  assert.match(session, /contextMaintenanceRequestId: pageMaintenanceRequestId/);
  assert.match(session, /if \(!isCurrentScope\(\)\) return;[\s\S]*?if \(confirm && resultStatus\?\.toLowerCase\(\) === 'completed' && resultRoute\) \{\s*window\.dispatchEvent/);
  assert.match(maintenanceDetail, /detail\?\.organizationId === String\(organizationId\)\s*&& detail\.maintenanceRequestId === String\(maintenanceId\)/);
  assert.match(maintenanceDetail, /assignmentDrawerOpen \|\| scheduleDrawerOpen\) return;\s*void load\(\)/);
  assert.match(maintenanceList, /detail\?\.organizationId === String\(organizationId\)\) void refetch\(\)/);
});

test('Wren keeps its current chat when a landlord chooses the property already open', async () => {
  const session = await source('contexts/WrenConversationContext.jsx');
  const choiceStart = session.indexOf('const propertyChoice = propertyChoiceRef.current;');
  const propertyChoice = session.slice(choiceStart, session.indexOf('const scopeRequest =', choiceStart));

  assert.match(propertyChoice, /propertyContextChoiceMessageId = propertyChoice\.messageId/);
  assert.ok(propertyChoice.includes('propertyContextOverrideRef.current = {'));
  assert.doesNotMatch(propertyChoice, /clearConversation\(/);
  assert.match(session, /confirmedContextPropertyId,\s+propertyContextChoiceMessageId,/);
  assert.doesNotMatch(session, /propertyContextChoiceMessageId = override\.messageId/);
  assert.match(session, /const serverConversationPropertyId = recordId\(readField\(response, 'conversationPropertyId', 'ConversationPropertyId'\)\)/);
  assert.match(session, /acceptedPropertyChoice\?\.pagePropertyId === confirmedContextPropertyId/);
  assert.match(session, /pendingConfirmation: \{ \.\.\.message\.pendingConfirmation, status: 'declined' \}/);
});

test('Wren floats in the launcher, welcome screen, and assistant replies and streams in one assistant row', async () => {
  const aiCenter = await source('pages/landlord/ai-center.jsx');
  const launcher = await source('layout/Dashboard/WrenLauncher.jsx');
  const mascot = await source('components/FloatingWren.jsx');
  const session = await source('contexts/WrenConversationContext.jsx');

  assert.match(aiCenter, /<FloatingWren placement="welcome"/);
  assert.match(aiCenter, /<FloatingWren placement="reply"/);
  assert.match(launcher, /aria-label="Wren AI"[\s\S]*?<FloatingWren placement="launcher"/);
  assert.match(launcher, /const homePosition = \{\s*left: .*safe-area-inset-right.*\s+top: .*safe-area-inset-bottom/);
  assert.match(launcher, /position: 'fixed',\s*\.\.\.\(launcherPosition \?\? homePosition\)/);
  assert.match(launcher, /onPointerDown=\{startDrag\}[\s\S]*?onPointerMove=\{moveDrag\}/);
  assert.match(launcher, /to="\/landlord\/ai-center" aria-label="Open full Wren chat"/);
  assert.match(aiCenter, /<WrenChatBody compact \//);
  assert.match(aiCenter, /<WrenChatBody \//);
  assert.match(mascot, /import wrenMascot from 'assets\/images\/logos\/wren-floating-forest\.webp'/);
  assert.match(mascot, /src=\{wrenMascot\}/);
  await access(path.join(srcRoot, 'assets/images/logos/wren-floating-forest.webp'));
  assert.match(mascot, /prefers-reduced-motion: reduce/);
  assert.match(aiCenter, /How can I help today\?/);
  assert.match(mascot, /theme\.palette\.mode === 'dark'/);
  assert.match(session, /streaming: true/);
  assert.match(aiCenter, /<AssistantMessage[\s\S]*?message=\{message\}/);
  assert.match(aiCenter, /message\.streaming && !message\.content[\s\S]*?\{message\.loadingReply\}/);
  assert.doesNotMatch(aiCenter, /\{thinking && \(\s*<Stack direction="row" spacing=\{1\.5\}/);
  assert.doesNotMatch(aiCenter, /RobotOutlined/);
});
test('Wren keeps an editable tenant draft on the draft-only chat path', async () => {
  const [workspace, session] = await Promise.all([source('pages/landlord/ai-center.jsx'), source('contexts/WrenConversationContext.jsx')]);
  assert.match(session, /tenantMessageDraft: readField\(value, 'tenantMessageDraft', 'TenantMessageDraft'\)/);
  assert.match(workspace, /label="Message draft"/);
  assert.match(workspace, /onClick=\{\(\) => onReviseDraft\(draftText\)\}/);
  assert.match(workspace, /onReviseDraft=\{message\.id === messages\.at\(-1\)\?\.id/);
  assert.match(workspace, /handleSend\(`Replace the draft with:\\n\$\{text\}`\)/);
});

test('Wren reloads persisted history after a repeated new-chat prompt reuses a conversation', async () => {
  const session = await source('contexts/WrenConversationContext.jsx');
  assert.match(session, /const hydrateReusedConversation = async \(id, version, scopeRequest\)/);
  assert.match(session, /const mappedMessages = asArray\(readField\(response, 'messages', 'Messages'\)\)\.map\(mapMessage\);\s+const latestScope = latestWrenResponseScope\(mappedMessages\);/);
  assert.match(session, /setHasResponseScope\(latestScope !== undefined\);\s+setMessages\(mappedMessages\);/);
  assert.match(session, /conversationId == null[\s\S]*?conversationReused[\s\S]*?await hydrateReusedConversation\(serverConversationId, version, scopeRequest\)/);
});
