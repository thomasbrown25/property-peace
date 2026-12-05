import { createContext, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { matchPath, useLocation, useNavigate } from 'react-router-dom';
import { useDispatch, useSelector } from 'react-redux';
import { aiFollowUpAPI } from 'api';
import { useDrawer } from 'contexts/DrawerContext';
import { useOrganization } from 'contexts/OrganizationContext';
import useAuth from 'hooks/useAuth';
import useFeatureReadiness from 'hooks/useFeatureReadiness';
import useOrganizationSummary from 'hooks/useOrganizationSummary';
import { isSubscriptionPaused, useSubscriptionStatus } from 'hooks/useSubscription';
import useWrenConversations from 'hooks/useWrenConversations';
import useWrenVoice from 'hooks/useWrenVoice';
import { getProperties } from 'store/property/property.action';
import { selectProperties, selectPropertiesOrganizationId } from 'store/property/property.selector';
import {
  createAICenterScopeGuard,
  getAICenterTenantCount,
  getCurrentOrganizationId,
  isAICenterRuntimeReady,
  isAICenterScopeEligible,
  makeAICenterScope
} from 'utils/aiCenterScope';
import { FEATURE_KEYS } from 'utils/featureReadiness';
import { createWrenChatRequestAttempt } from 'utils/wrenChatRequestAttempt';
import {
  getWrenNewChatGreeting,
  sortWrenConversationsMostRecentFirst
} from 'utils/wrenConversations';
import { presentPersistedWrenAssistantMessage, presentPersistedWrenUserMessage } from 'utils/wrenHistoryPresentation';
import { hasWrenDisplayValue, isZeroWrenMetricValue } from 'utils/wrenMetricValue';
import { resolveWrenAutoNavigation } from 'utils/wrenNavigation';
import { isTenantMessageConfirmation, latestWrenConfirmation, parseWrenVoiceConfirmation } from 'utils/wrenVoiceConfirmation';
import { getWrenChecklistCameraIntent } from 'utils/wrenChecklistCamera';
import { chooseWrenPropertyContext, readWrenPropertyContextChoice } from 'utils/wrenPropertyContext';
import { latestWrenResponseScope, readWrenResponseScope } from 'utils/wrenResponseScope';
import { getWrenScopeSwitch, isWrenScopeSwitchCommand } from 'utils/wrenScopeSwitch';
import axiosServices from 'utils/axios';

const WrenConversationContext = createContext(null);
export const WREN_MAINTENANCE_CONFIRMED_EVENT = 'wren-maintenance-confirmed';
export const WREN_PROPERTY_RENAMED_EVENT = 'wren-property-renamed';
export const WREN_CHECKLIST_CHANGED_EVENT = 'wren-checklist-changed';
export const WREN_HANDOFF_CHECKLIST_CHANGED_EVENT = 'wren-handoff-checklist-changed';
const emptyArray = [];
const propertyRoutePatterns = [
  '/landlord/property/:propertyId/*',
  '/landlord/property-activity/:propertyId',
  '/landlord/checklists/property/:propertyId/*',
  '/landlord/inspection/:propertyId/*'
];
const checklistRoutePatterns = [
  '/landlord/checklists/property/:propertyId/unit/:unitId/checklist/:checklistId',
  '/landlord/checklists/property/:propertyId/checklist/:checklistId',
  '/landlord/checklist/:checklistId'
];

const recordId = (value) => /^[1-9]\d*$/.test(String(value ?? '')) ? String(value) : null;

export function useWrenConversation() {
  return useContext(WrenConversationContext);
}

const LOADING_REPLIES = [
  'Let me take a look…',
  'On it…',
  'One moment…',
  'Let me check…',
  'Give me a second…',
  'I’ll look into that…',
  'Let me see what I can find…',
  'Let me pull that together…'
];
export const readField = (value, ...keys) => {
  for (const key of keys) {
    if (value?.[key] !== undefined && value?.[key] !== null) return value[key];
  }
  return undefined;
};

const asArray = (value) => (Array.isArray(value) ? value : emptyArray);

const unwrapData = (response) => readField(response, 'data', 'Data') ?? response;

const readChecklistPhoto = (value) => {
  const checklistId = recordId(readField(value, 'checklistId', 'ChecklistId'));
  const itemId = recordId(readField(value, 'itemId', 'ItemId'));
  const itemLabel = readField(value, 'itemLabel', 'ItemLabel');
  return checklistId && itemId && typeof itemLabel === 'string' ? { checklistId, itemId, itemLabel } : null;
};

const readMaintenanceResultRoute = (value) => {
  const route = readField(value, 'resultRoute', 'ResultRoute');
  return typeof route === 'string' && /^\/landlord\/maintenance\/\d+$/.test(route) ? route : null;
};

const readPropertyResultRoute = (value) => {
  const route = readField(value, 'resultRoute', 'ResultRoute');
  return typeof route === 'string' && /^\/landlord\/property\/[1-9]\d*\?tab=settings$/.test(route) ? route : null;
};

const mapConfirmation = (value) => {
  if (!value) return null;
  return {
    id: readField(value, 'id', 'Id'),
    actionLabel: readField(value, 'actionLabel', 'ActionLabel') || 'Wren AI action',
    prompt: readField(value, 'prompt', 'Prompt') || 'Please confirm this action.',
    status: readField(value, 'status', 'Status') || 'Pending',
    expiresAt: readField(value, 'expiresAt', 'ExpiresAt'),
    resultRoute: readMaintenanceResultRoute(value) ?? readPropertyResultRoute(value)
  };
};

const mapDashboardRows = (value) => asArray(value).map((item) => ({
  title: readField(item, 'title', 'Title'),
  detail: readField(item, 'detail', 'Detail'),
  value: readField(item, 'value', 'Value')
})).filter((item) => hasWrenDisplayValue(item.title) || hasWrenDisplayValue(item.detail));

const mapDashboardReconciliation = (value) => {
  if (!value) return null;
  const scheduledRent = mapDashboardRows(readField(value, 'scheduledRent', 'ScheduledRent'));
  const cashReceipts = mapDashboardRows(readField(value, 'cashReceipts', 'CashReceipts'));
  return scheduledRent.length || cashReceipts.length ? { scheduledRent, cashReceipts } : null;
};

const mapMessage = (value) => {
  const role = String(readField(value, 'role', 'Role') || 'assistant').toLowerCase();
  const content = readField(value, 'content', 'Content') || '';
  const activityLabel = readField(value, 'activityLabel', 'ActivityLabel');
  const activityStatus = readField(value, 'activityStatus', 'ActivityStatus');
  const metrics = asArray(readField(value, 'metrics', 'Metrics')).map((metric) => ({
    label: readField(metric, 'label', 'Label'),
    value: readField(metric, 'value', 'Value'),
    money: Boolean(readField(metric, 'money', 'Money'))
  })).filter((metric) => hasWrenDisplayValue(metric.label) && hasWrenDisplayValue(metric.value));
  const items = asArray(readField(value, 'items', 'Items')).map((item) => ({
    title: readField(item, 'title', 'Title'),
    detail: readField(item, 'detail', 'Detail'),
    value: readField(item, 'value', 'Value')
  })).filter((item) => hasWrenDisplayValue(item.title) || hasWrenDisplayValue(item.detail));
  const hasDetails = items.length > 0 || metrics.some((metric) => !isZeroWrenMetricValue(metric.value));

  return {
    id: readField(value, 'id', 'Id') || `${readField(value, 'role', 'Role')}-${Date.now()}-${Math.random()}`,
    role,
    content: presentPersistedWrenAssistantMessage(role, presentPersistedWrenUserMessage(role, content)),
    followUpQuestion: readField(value, 'followUpQuestion', 'FollowUpQuestion'),
    createdAt: readField(value, 'createdAt', 'CreatedAt'),
    tool: hasDetails && activityLabel && activityStatus
      ? { label: activityLabel, status: activityStatus }
      : null,
    metrics: hasDetails ? metrics : [],
    items,
    dashboardReconciliation: mapDashboardReconciliation(readField(value, 'dashboardReconciliation', 'DashboardReconciliation')),
    checklistPhoto: readChecklistPhoto(readField(value, 'checklistPhoto', 'ChecklistPhoto')),
    tenantMessageDraft: readField(value, 'tenantMessageDraft', 'TenantMessageDraft'),
    pendingConfirmation: mapConfirmation(readField(value, 'pendingConfirmation', 'PendingConfirmation')),
    responseScope: readField(value, 'responseScope', 'ResponseScope')
  };
};

const mapChatResponse = (value) =>
  mapMessage({
    id: readField(value, 'assistantMessageId', 'AssistantMessageId'),
    role: 'assistant',
    content: readField(value, 'content', 'Content'),
    followUpQuestion: readField(value, 'followUpQuestion', 'FollowUpQuestion'),
    activityLabel: readField(value, 'activityLabel', 'ActivityLabel'),
    activityStatus: readField(value, 'activityStatus', 'ActivityStatus'),
    metrics: readField(value, 'metrics', 'Metrics'),
    items: readField(value, 'items', 'Items'),
    dashboardReconciliation: readField(value, 'dashboardReconciliation', 'DashboardReconciliation'),
    checklistPhoto: readField(value, 'checklistPhoto', 'ChecklistPhoto'),
    tenantMessageDraft: readField(value, 'tenantMessageDraft', 'TenantMessageDraft'),
    pendingConfirmation: readField(value, 'pendingConfirmation', 'PendingConfirmation'),
    responseScope: readField(value, 'responseScope', 'ResponseScope')
  });

const errorMessage = (error, fallback) =>
  readField(error, 'message', 'Message') || readField(error?.response?.data, 'message', 'Message') || fallback;

export function WrenConversationProvider({ children }) {
  const dispatch = useDispatch();
  const drawer = useDrawer();
  const location = useLocation();
  const navigate = useNavigate();
  const isFullPage = Boolean(matchPath('/landlord/ai-center', location.pathname));
  const isFullPageRef = useRef(isFullPage);
  isFullPageRef.current = isFullPage;
  const [activated, setActivated] = useState(false);
  const [dockOpen, setDockOpen] = useState(false);
  const wasFullPage = useRef(isFullPage);
  const { status: subscriptionStatus, loading: subscriptionLoading } = useSubscriptionStatus();
  const subscriptionUnavailable = subscriptionLoading || isSubscriptionPaused(subscriptionStatus);
  const trialExpired = subscriptionStatus?.isTrialActive && (subscriptionStatus.trialDaysRemaining == null || subscriptionStatus.trialDaysRemaining <= 0);
  const dockUnavailable = subscriptionUnavailable || trialExpired;
  const enabled = isFullPage ? !subscriptionUnavailable : activated && !dockUnavailable;
  const chatParams = new URLSearchParams(location.search);
  const startsNewChat = isFullPage && chatParams.get('new') === '1';
  const requestedPropertyId = startsNewChat ? chatParams.get('propertyId') : null;
  const requestedConversationId = isFullPage && !startsNewChat ? chatParams.get('conversationId') : null;
  const routeSelectionKey = startsNewChat || requestedConversationId ? location.key : null;
  const [appliedSelectionKey, setAppliedSelectionKey] = useState(null);
  const propertyFromRoute = propertyRoutePatterns.map((path) => matchPath(path, location.pathname)).find(Boolean)?.params.propertyId;
  const pagePropertyId = /^[1-9]\d*$/.test(propertyFromRoute ?? '') ? propertyFromRoute : null;
  const maintenanceFromRoute = matchPath('/landlord/maintenance/:maintenanceId', location.pathname)?.params.maintenanceId;
  const pageMaintenanceRequestId = /^[1-9]\d*$/.test(maintenanceFromRoute ?? '') ? maintenanceFromRoute : null;
  const pageLeaseId = recordId(matchPath('/landlord/leases/:leaseId/*', location.pathname)?.params.leaseId);
  const pageListingId = recordId(matchPath('/landlord/listings/:listingId/*', location.pathname)?.params.listingId);
  const pageChecklistId = recordId(checklistRoutePatterns.map((pattern) => matchPath(pattern, location.pathname)).find(Boolean)?.params.checklistId);
  const pageHandoffId = recordId(matchPath('/landlord/checklists/handoff/:transitionId', location.pathname)?.params.transitionId);
  const pageContextKey = pagePropertyId ? `property:${pagePropertyId}` : pageLeaseId ? `lease:${pageLeaseId}` :
    pageListingId ? `listing:${pageListingId}` : pageHandoffId ? `handoff:${pageHandoffId}` :
      pageMaintenanceRequestId ? `maintenance:${pageMaintenanceRequestId}` : null;

  const selectionVersionRef = useRef(0);
  const initialSelectionPendingRef = useRef(false);
  const scopeGuardRef = useRef(createAICenterScopeGuard());
  const lastLoadingReplyRef = useRef(null);
  const streamAbortRef = useRef(null);
  const propertyChoiceRef = useRef(null);
  const propertyContextOverrideRef = useRef(null);
  const activePhotoMessageRef = useRef(null);
  const chatRequestAttemptRef = useRef(createWrenChatRequestAttempt());
  // Explicit New chat actions must not be coalesced with a launcher prompt.
  // Keep this through a failed retry, then clear it only after a fresh turn succeeds.
  const forceNewConversationRef = useRef(false);
  const { user } = useAuth();
  const { currentOrganization, loading: organizationLoading } = useOrganization();
  const userId = user?.id ?? user?.Id ?? user?.email ?? user?.Email ?? null;
  const organizationId = getCurrentOrganizationId(currentOrganization);
  const properties = useSelector(selectProperties);
  const propertiesOrganizationId = useSelector(selectPropertiesOrganizationId);
  const aiScopeEligible = enabled && isAICenterScopeEligible({ userId, currentOrganization, organizationLoading });
  const aiScope = useMemo(() => makeAICenterScope({ userId, organizationId }), [organizationId, userId]);
  // Synchronize during render so same-organization loading transitions close
  // currentness immediately, rather than waiting for effect cleanup.
  const aiRuntime = scopeGuardRef.current.synchronize(aiScope, aiScopeEligible);
  const currentScopeRef = useRef(aiRuntime);
  currentScopeRef.current = aiRuntime;
  const { data: summary, loading: summaryLoading, error: summaryError } = useOrganizationSummary({ enabled });
  const { presentation: wrenReadiness } = useFeatureReadiness(FEATURE_KEYS.wrenAi, { enabled });

  const [messages, setMessages] = useState([]);
  const [input, setInput] = useState('');
  const [thinking, setThinking] = useState(false);
  const { conversations, isLoading: conversationsLoading, mutate: mutateConversations } = useWrenConversations({ enabled });
  const [selectedConversationId, setSelectedConversationId] = useState(null);
  const conversationIdRef = useRef(null);
  const [selectedConversationTitle, setSelectedConversationTitle] = useState(null);
  const [activePropertyId, setActivePropertyId] = useState(null);
  const [responseScopePropertyId, setResponseScopePropertyId] = useState(null);
  const [hasResponseScope, setHasResponseScope] = useState(false);
  const [selectedArchived, setSelectedArchived] = useState(false);
  const [conversationLoading, setConversationLoading] = useState(false);
  const [conversationError, setConversationError] = useState('');
  const [confirmationLoading, setConfirmationLoading] = useState({});
  const [confirmationErrors, setConfirmationErrors] = useState({});
  const [checklistCamera, setChecklistCamera] = useState(null);
  const [stateScopeGeneration, setStateScopeGeneration] = useState(null);
  const aiRuntimeReady = isAICenterRuntimeReady({ runtime: aiRuntime, stateGeneration: stateScopeGeneration });
  const sortedConversations = useMemo(
    () => sortWrenConversationsMostRecentFirst(conversations.filter((item) => !readField(item, 'isArchived', 'IsArchived'))),
    [conversations]
  );
  const cachedSelection = selectedConversationId != null
    ? conversations.find((item) => String(readField(item, 'id', 'Id')) === String(selectedConversationId))
    : null;
  const conversationTitle = selectedConversationTitle || readField(cachedSelection, 'title', 'Title');
  const selectionIsArchived = Boolean(readField(cachedSelection, 'isArchived', 'IsArchived'));
  const chatArchived = selectedArchived || selectionIsArchived;
  const routeSelectionPending = Boolean(routeSelectionKey && routeSelectionKey !== appliedSelectionKey);
  const permanentlyUnavailable = !aiRuntimeReady || !wrenReadiness.canInvoke || chatArchived || Boolean(conversationError);
  const chatUnavailable = permanentlyUnavailable || conversationLoading || routeSelectionPending;
  const chatSendBlocked = chatUnavailable || thinking;
  const requestChecklistCamera = (messageId) => {
    const latestMessage = messages.at(-1);
    if (latestMessage?.id !== messageId || !latestMessage.checklistPhoto) return false;
    setChecklistCamera({ messageId, captureVersion: 0 });
    return true;
  };
  const requestChecklistCameraCapture = (messageId) => {
    setChecklistCamera((current) => current?.messageId === messageId
      ? { ...current, captureVersion: current.captureVersion + 1 }
      : current);
  };
  const closeChecklistCamera = (messageId) => {
    setChecklistCamera((current) => current?.messageId === messageId ? null : current);
  };
  const handleVoiceTurn = async (transcript) => {
    if (streamAbortRef.current || thinking || conversationLoading || routeSelectionPending) {
      return { deferred: true, reply: 'I’m still working. I’ll get to what you just said next.' };
    }
    if (chatUnavailable) return 'This chat isn’t ready. Try again when Wren is available.';
    const latestPhotoMessage = messages.at(-1);
    if (latestPhotoMessage?.checklistPhoto) {
      const cameraIntent = getWrenChecklistCameraIntent(transcript, {
        cameraOpen: checklistCamera?.messageId === latestPhotoMessage.id
      });
      if (cameraIntent === 'capture') {
        requestChecklistCameraCapture(latestPhotoMessage.id);
        return 'Taking the photo now.';
      }
      if (cameraIntent === 'open' && requestChecklistCamera(latestPhotoMessage.id)) {
        return 'Opening the camera. Say “take photo” when you are ready.';
      }
    }
    if (propertyChoiceRef.current?.pageContextKey === pageContextKey) return handleSend(transcript, { voiceMode: true });
    const pendingMessage = latestWrenConfirmation(messages);
    const confirmation = pendingMessage?.pendingConfirmation;
    const confirm = parseWrenVoiceConfirmation(transcript, confirmation?.actionLabel);
    const paymentReview = drawer.paymentAddInitialSelection?.wrenPayment;

    if (confirm === null || !confirmation?.id) {
      return handleSend(transcript, { voiceMode: true });
    }
    if (confirmationLoading[confirmation.id]) return 'That change is already being processed.';
    if (confirm && paymentReview && paymentReview.confirmationId === confirmation.id &&
      (pageLeaseId && paymentReview.leaseId !== pageLeaseId || pagePropertyId && paymentReview.propertyId !== pagePropertyId &&
        propertyContextOverrideRef.current?.propertyId !== paymentReview.propertyId)) {
      return `This payment is for ${paymentReview.propertyName || 'the other property'}. Open that property or ask me to prepare a new payment.`;
    }
    if (activePropertyId != null && pagePropertyId && String(activePropertyId) !== pagePropertyId &&
      propertyContextOverrideRef.current?.pageContextKey !== pageContextKey) {
      return 'You’ve moved to a different property. Ask me to prepare the change for the property you mean.';
    }

    return handleResolveConfirmation(pendingMessage.id, confirmation.id, confirm,
      String(drawer.paymentAddInitialSelection?.wrenPayment?.confirmationId) === String(confirmation.id));
  };

  const voice = useWrenVoice({
    enabled: !permanentlyUnavailable && !summaryLoading,
    greetingEnabled: !isFullPage && dockOpen && aiScopeEligible,
    contextKey: aiRuntime.generation,
    organizationId,
    onTurn: handleVoiceTurn
  });
  const voiceActive = voice.phase !== 'idle';
  activePhotoMessageRef.current = messages.at(-1)?.checklistPhoto ? messages.at(-1).id : null;
  const showFollowUpReplies = Boolean(messages.at(-1)?.followUpQuestion) && !chatSendBlocked && !summaryLoading && !input;
  const summaryProperties = asArray(readField(summary, 'properties', 'Properties'));
  const matchesActiveProperty = (property) => String(readField(property, 'id', 'Id')) === String(activePropertyId);
  const scopedProperties = String(propertiesOrganizationId) === String(organizationId) ? properties : emptyArray;
  const availableProperties = useMemo(() => {
    const uniqueProperties = new Map();
    [...summaryProperties, ...scopedProperties].forEach((property) => {
      const id = readField(property, 'id', 'Id');
      if (id != null) uniqueProperties.set(String(id), property);
    });
    return [...uniqueProperties.values()].sort((left, right) => {
      const leftLabel = readField(left, 'name', 'Name') || readField(left, 'streetAddress', 'StreetAddress') || '';
      const rightLabel = readField(right, 'name', 'Name') || readField(right, 'streetAddress', 'StreetAddress') || '';
      return leftLabel.localeCompare(rightLabel);
    });
  }, [scopedProperties, summaryProperties]);
  const activeProperty = activePropertyId != null
    ? availableProperties.find(matchesActiveProperty)
    : null;
  const responseScopeProperty = responseScopePropertyId != null
    ? availableProperties.find((property) => String(readField(property, 'id', 'Id')) === String(responseScopePropertyId))
    : null;
  const propertyLabel = readField(activeProperty, 'name', 'Name') || readField(activeProperty, 'streetAddress', 'StreetAddress')
    || readField(activeProperty, 'address', 'Address');
  const responseScopeLabel = readField(responseScopeProperty, 'name', 'Name') || readField(responseScopeProperty, 'streetAddress', 'StreetAddress')
    || readField(responseScopeProperty, 'address', 'Address');
  const pageProperty = availableProperties.find((property) => String(readField(property, 'id', 'Id')) === pagePropertyId);
  const pagePropertyLabel = readField(pageProperty, 'name', 'Name') || readField(pageProperty, 'streetAddress', 'StreetAddress');
  const selectedScopeLabel = hasResponseScope
    ? responseScopePropertyId == null ? 'All properties' : responseScopeLabel || 'Selected property'
    : activePropertyId == null ? 'All properties' : propertyLabel || 'Selected property';
  const clearConversation = ({ id = null, propertyId = null, forceNewConversation = false } = {}) => {
    voice.end();
    setChecklistCamera(null);
    propertyChoiceRef.current = null;
    propertyContextOverrideRef.current = null;
    if (drawer.paymentAddInitialSelection?.wrenPayment) drawer.closePaymentAddDrawer();
    initialSelectionPendingRef.current = false;
    selectionVersionRef.current += 1;
    streamAbortRef.current?.abort();
    streamAbortRef.current = null;
    chatRequestAttemptRef.current.reset();
    forceNewConversationRef.current = forceNewConversation;
    setMessages([]);
    setInput('');
    setThinking(false);
    selectConversationId(id);
    setSelectedConversationTitle(null);
    setActivePropertyId(propertyId);
    setResponseScopePropertyId(null);
    setHasResponseScope(false);
    setSelectedArchived(false);
    setConversationLoading(id != null);
    setConversationError('');
    setConfirmationLoading({});
    setConfirmationErrors({});
  };

  const startNewConversation = (propertyId = null) => {
    if (isFullPage) {
      forceNewConversationRef.current = true;
      const propertyQuery = propertyId == null ? '' : `&propertyId=${encodeURIComponent(propertyId)}`;
      navigate(`/landlord/ai-center?new=1${propertyQuery}`, { replace: selectedConversationId == null });
      return;
    }
    clearConversation({ propertyId, forceNewConversation: true });
    const greeting = getWrenNewChatGreeting(user);
    setMessages([{ id: `assistant-greeting-${selectionVersionRef.current}`, role: 'assistant', content: greeting }]);
    voice.speakGreeting(greeting);
  };

  const openDock = () => {
    if (dockUnavailable) return;
    setActivated(true);
    setDockOpen(true);
  };
  const closeDock = () => setDockOpen(false);

  useEffect(() => {
    if (isFullPage) setActivated(true);
    if (wasFullPage.current && !isFullPage && voiceActive) setDockOpen(true);
    wasFullPage.current = isFullPage;
  }, [isFullPage, voiceActive]);

  useEffect(() => {
    if (selectionIsArchived) setSelectedArchived(true);
  }, [selectionIsArchived]);

  useEffect(() => {
    if (propertyChoiceRef.current?.pageContextKey !== pageContextKey) propertyChoiceRef.current = null;
    if (propertyContextOverrideRef.current?.pageContextKey !== pageContextKey) propertyContextOverrideRef.current = null;
  }, [pageContextKey]);

  const handleSelectConversation = async (id) => {
    if (!aiScopeEligible) return;
    clearConversation({ id });
    const scopeRequest = scopeGuardRef.current.capture(aiScope);
    const version = selectionVersionRef.current;
    try {
      const response = unwrapData(await aiFollowUpAPI.getConversation(id, { headers: { 'X-Organization-Id': String(organizationId) } }));
      if (selectionVersionRef.current !== version || !scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) return;
      selectConversationId(readField(response, 'id', 'Id') ?? id);
      setSelectedConversationTitle(readField(response, 'title', 'Title') ?? null);
      setActivePropertyId(readField(response, 'propertyId', 'PropertyId') ?? null);
      const mappedMessages = asArray(readField(response, 'messages', 'Messages')).map(mapMessage);
      const latestScope = latestWrenResponseScope(mappedMessages);
      setResponseScopePropertyId(latestScope?.propertyId ?? null);
      setHasResponseScope(latestScope !== undefined);
      if (readField(response, 'isArchived', 'IsArchived')) setSelectedArchived(true);
      setMessages(mappedMessages);
    } catch (error) {
      if (selectionVersionRef.current !== version || !scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) return;
      setConversationError(errorMessage(error, 'Could not load this conversation. Please try again.'));
    } finally {
      if (selectionVersionRef.current === version && scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) {
        setConversationLoading(false);
      }
    }
  };

  const hydrateReusedConversation = async (id, version, scopeRequest) => {
    try {
      const response = unwrapData(await aiFollowUpAPI.getConversation(id, {
        headers: { 'X-Organization-Id': String(organizationId) }
      }));
      if (
        selectionVersionRef.current !== version ||
        !scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current) ||
        String(conversationIdRef.current) !== String(id)
      ) return;
      setSelectedConversationTitle(readField(response, 'title', 'Title') ?? null);
      setActivePropertyId(readField(response, 'propertyId', 'PropertyId') ?? null);
      const mappedMessages = asArray(readField(response, 'messages', 'Messages')).map(mapMessage);
      const latestScope = latestWrenResponseScope(mappedMessages);
      setResponseScopePropertyId(latestScope?.propertyId ?? null);
      setHasResponseScope(latestScope !== undefined);
      setMessages(mappedMessages);
    } catch {
      // The completed response remains visible if the history reload is temporarily unavailable.
    }
  };

  useEffect(() => {
    const scopeRequest = scopeGuardRef.current.beginScope(aiScope, aiScopeEligible);
    currentScopeRef.current = scopeRequest;
    clearConversation();
    initialSelectionPendingRef.current = aiScopeEligible && !routeSelectionKey && !pagePropertyId && !pageMaintenanceRequestId;
    setAppliedSelectionKey(null);
    setStateScopeGeneration(scopeRequest.generation);

    const disposeScope = () => {
      // Invalidate before aborting in case an adapter ignores cancellation.
      scopeGuardRef.current.dispose();
      selectionVersionRef.current += 1;
      streamAbortRef.current?.abort();
    };

    return disposeScope;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [aiScope.scopeKey, aiScopeEligible]);

  useEffect(() => {
    if (!aiRuntimeReady || !routeSelectionPending) return;
    setAppliedSelectionKey(routeSelectionKey);
    if (requestedConversationId != null && String(conversationIdRef.current) === requestedConversationId) return;
    if (startsNewChat) clearConversation({ propertyId: requestedPropertyId, forceNewConversation: true });
    else void handleSelectConversation(requestedConversationId);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [aiRuntimeReady, routeSelectionKey, routeSelectionPending, startsNewChat, requestedPropertyId, requestedConversationId]);

  useEffect(() => {
    if (pagePropertyId || pageMaintenanceRequestId) initialSelectionPendingRef.current = false;
    if (!aiRuntimeReady || routeSelectionKey || !initialSelectionPendingRef.current || conversationsLoading) return;
    initialSelectionPendingRef.current = false;
    const latestId = readField(sortedConversations[0], 'id', 'Id');
    if (latestId != null) handleSelectConversation(latestId);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [aiRuntimeReady, routeSelectionKey, pagePropertyId, pageMaintenanceRequestId, conversationsLoading, sortedConversations]);

  const selectConversationId = (id) => {
    // Consecutive voice turns can be submitted before React renders the first server conversation ID.
    conversationIdRef.current = id;
    setSelectedConversationId(id);
  };

  const handleSend = async (suggestedPrompt, { voiceMode = false, cancelPaymentDraft = false } = {}) => {
    const incomingPrompt = (suggestedPrompt ?? input).trim();
    if (!incomingPrompt) return;
    if (cancelPaymentDraft && (chatSendBlocked || streamAbortRef.current)) return 'Wren is busy. Try cancelling again in a moment.';
    if (streamAbortRef.current || conversationLoading || routeSelectionPending) {
      return voiceMode ? { deferred: true, reply: 'I’m still working. I’ll get to that next.' } : undefined;
    }
    if (chatUnavailable) return voiceMode ? 'This chat isn’t ready. Try again when Wren is available.' : undefined;
    setChecklistCamera(null);
    initialSelectionPendingRef.current = false;
    if (!voiceMode) voice.end();

    let prompt = incomingPrompt;
    const selectedPropertyId = activePropertyId;
    const switchingScope = isWrenScopeSwitchCommand(incomingPrompt);
    let propertyContextChoiceMessageId = null;
    let acceptedPropertyChoice = null;
    const propertyChoice = propertyChoiceRef.current;
    if (!cancelPaymentDraft && !switchingScope && propertyChoice && propertyChoice.pageContextKey === pageContextKey && propertyChoice.conversationId === conversationIdRef.current) {
      const chosenId = chooseWrenPropertyContext(incomingPrompt, propertyChoice);
      if (chosenId == null) {
        const clarification = `Say ${propertyChoice.chatPropertyName} or ${propertyChoice.pagePropertyName} so I use the right property.`;
        setMessages((current) => [...current, { id: `property-choice-${Date.now()}`, role: 'assistant', content: clarification }]);
        if (suggestedPrompt == null) setInput('');
        return clarification;
      }
      prompt = propertyChoice.originalPrompt;
      propertyChoiceRef.current = null;
      acceptedPropertyChoice = propertyChoice;
      propertyContextChoiceMessageId = propertyChoice.messageId;
      propertyContextOverrideRef.current = {
        pageContextKey,
        conversationId: conversationIdRef.current,
        propertyId: chosenId
      };
    } else {
      propertyChoiceRef.current = null;
    }

    if (!voiceMode && !cancelPaymentDraft && !acceptedPropertyChoice) {
      const pending = latestWrenConfirmation(messages);
      const confirmation = pending?.pendingConfirmation;
      if (isTenantMessageConfirmation(confirmation) && confirmation.id) {
        const decision = parseWrenVoiceConfirmation(prompt, confirmation.actionLabel);
        if (decision !== null) {
          if (suggestedPrompt == null) setInput('');
          if (!confirmationLoading[confirmation.id]) return handleResolveConfirmation(pending.id, confirmation.id, decision);
          return;
        }
      }
    }

    const scopeRequest = scopeGuardRef.current.capture(aiScope);
    const version = selectionVersionRef.current;
    const conversationId = conversationIdRef.current;
    const contextPropertyId = pagePropertyId;
    const override = propertyContextOverrideRef.current;
    const confirmedContextPropertyId = !switchingScope && override?.pageContextKey === pageContextKey && override?.conversationId === conversationId
      ? override.propertyId : null;
    const requestAttempt = chatRequestAttemptRef.current.begin({
      message: prompt,
      conversationId,
      scopeKey: JSON.stringify([aiScope.scopeKey, selectedPropertyId, contextPropertyId, confirmedContextPropertyId,
        propertyContextChoiceMessageId, pageMaintenanceRequestId, pageChecklistId, pageLeaseId, pageListingId, pageHandoffId,
        conversationId == null && forceNewConversationRef.current])
    });
    const optimisticId = `user-${Date.now()}`;
    const assistantPlaceholderId = `assistant-stream-${Date.now()}`;
    const controller = new AbortController();
    streamAbortRef.current = controller;
    const loadingReplies = LOADING_REPLIES.filter((reply) => reply !== lastLoadingReplyRef.current);
    const loadingReply = loadingReplies[Math.floor(Math.random() * loadingReplies.length)];
    lastLoadingReplyRef.current = loadingReply;

    setMessages((current) => [
      ...current,
      { id: optimisticId, role: 'user', content: prompt },
      { id: assistantPlaceholderId, role: 'assistant', content: '', streaming: true, loadingReply }
    ]);
    if (suggestedPrompt == null) setInput('');
    setThinking(true);

    let completedResponse = null;
    let voiceReply = null;
    try {
      await aiFollowUpAPI.streamChat(prompt, conversationId, requestAttempt.clientRequestId, {
        forceNewConversation: conversationId == null && forceNewConversationRef.current,
        propertyId: conversationId == null ? selectedPropertyId : null,
        contextPropertyId,
        confirmedContextPropertyId,
        propertyContextChoiceMessageId,
        contextMaintenanceRequestId: pageMaintenanceRequestId,
        contextChecklistId: pageChecklistId,
        contextHandoffChecklistId: pageHandoffId,
        contextLeaseId: pageLeaseId,
        contextListingId: pageListingId,
        clientTimeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
        voiceMode,
        organizationId,
        signal: controller.signal,
        onEvent: (event) => {
          if (selectionVersionRef.current !== version || !scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) return;
          if (event.type === 'content.delta') {
            setMessages((current) =>
              current.map((message) =>
                message.id === assistantPlaceholderId
                  ? { ...message, content: `${message.content || ''}${event.delta || ''}` }
                  : message
              )
            );
            return;
          }
          if (event.type === 'completed') {
            completedResponse = event.response;
            voiceReply = event.voiceReply;
            return;
          }
          if (event.type === 'error') throw new Error(event.message || 'Wren AI could not complete this request.');
        }
      });

      if (
        selectionVersionRef.current !== version
        || !scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)
      ) return;
      if (!completedResponse) throw new Error('Wren AI could not complete this request. Please try again.');
      const response = completedResponse;
      chatRequestAttemptRef.current.succeed(requestAttempt);
      forceNewConversationRef.current = false;
      const serverConversationId = readField(response, 'conversationId', 'ConversationId');
      const title = readField(response, 'conversationTitle', 'ConversationTitle') || conversationTitle || 'Untitled conversation';
      const userMessageId = readField(response, 'userMessageId', 'UserMessageId');
      const assistantMessageId = readField(response, 'assistantMessageId', 'AssistantMessageId');
      selectConversationId(serverConversationId);
      const contextChoice = readWrenPropertyContextChoice(readField(response, 'propertyContextChoice', 'PropertyContextChoice'));
      if (contextChoice) {
        propertyChoiceRef.current = {
          ...contextChoice,
          pageContextKey,
          messageId: assistantMessageId,
          originalPrompt: prompt,
          conversationId: serverConversationId
        };
      }
      const hasConversationPropertyId = Object.hasOwn(response, 'conversationPropertyId') || Object.hasOwn(response, 'ConversationPropertyId');
      const serverConversationPropertyId = recordId(readField(response, 'conversationPropertyId', 'ConversationPropertyId'));
      const responseScope = readWrenResponseScope(response);
      const draftsDiscarded = Boolean(readField(response, 'draftsDiscarded', 'DraftsDiscarded'));
      const switchedConversationProperty = hasConversationPropertyId && (switchingScope ||
        acceptedPropertyChoice?.pagePropertyId === confirmedContextPropertyId) &&
        serverConversationPropertyId !== recordId(selectedPropertyId);
      if (switchingScope && switchedConversationProperty) propertyContextOverrideRef.current = null;
      if (hasConversationPropertyId) setActivePropertyId(serverConversationPropertyId);
      if (responseScope !== undefined) {
        setResponseScopePropertyId(responseScope.propertyId);
        setHasResponseScope(true);
      } else {
        setResponseScopePropertyId(null);
        setHasResponseScope(false);
      }
      if (draftsDiscarded) {
        propertyChoiceRef.current = null;
        if (drawer.paymentAddInitialSelection?.wrenPayment) drawer.closePaymentAddDrawer();
      }
      if (switchedConversationProperty && drawer.paymentAddInitialSelection?.wrenPayment) drawer.closePaymentAddDrawer();
      const checklistPhoto = readChecklistPhoto(readField(response, 'checklistPhoto', 'ChecklistPhoto'));
      if (checklistPhoto) window.dispatchEvent(new CustomEvent(WREN_CHECKLIST_CHANGED_EVENT, {
        detail: { organizationId: String(organizationId), checklistId: checklistPhoto.checklistId, itemId: checklistPhoto.itemId }
      }));
      const changedHandoffId = recordId(readField(response, 'changedHandoffChecklistId', 'ChangedHandoffChecklistId'));
      if (changedHandoffId) window.dispatchEvent(new CustomEvent(WREN_HANDOFF_CHECKLIST_CHANGED_EVENT, {
        detail: { organizationId: String(organizationId), handoffId: changedHandoffId }
      }));
      const preview = readField(response, 'recordPaymentPreview', 'RecordPaymentPreview');
      const previewLeaseId = recordId(readField(preview, 'leaseId', 'LeaseId'));
      if (previewLeaseId) {
        const confirmation = mapConfirmation(readField(response, 'pendingConfirmation', 'PendingConfirmation'));
        const assistantId = readField(response, 'assistantMessageId', 'AssistantMessageId');
        const dismissPaymentReview = async () => {
          // This callback belongs to the response that opened this review. Do not
          // turn a delayed close into a cancellation in whichever chat is selected
          // later; that could cancel an unrelated draft.
          if (String(conversationIdRef.current) !== String(serverConversationId)) {
            drawer.closePaymentAddDrawer();
            return;
          }
          if (confirmation?.id) return handleResolveConfirmation(assistantId, confirmation.id, false, true);
          return handleSend('cancel this payment', { cancelPaymentDraft: true });
        };
        drawer.openPaymentAddDrawer({ wrenPayment: {
          leaseId: previewLeaseId,
          propertyId: recordId(readField(preview, 'propertyId', 'PropertyId')),
          propertyName: readField(preview, 'propertyName', 'PropertyName'),
          unitName: readField(preview, 'unitName', 'UnitName'),
          amount: readField(preview, 'amount', 'Amount'),
          paymentDate: readField(preview, 'paymentDate', 'PaymentDate'),
          reference: readField(preview, 'reference', 'Reference'),
          isReadyForConfirmation: Boolean(confirmation?.id && readField(preview, 'isReadyForConfirmation', 'IsReadyForConfirmation')),
          confirmationId: confirmation?.id,
          onResolve: confirmation?.id
            ? (confirm) => handleResolveConfirmation(assistantId, confirmation.id, confirm, true)
            : null,
          // A partial payment preview has no confirmation to decline, so its draft
          // would otherwise remain the latest server-side state after the drawer is
          // dismissed. Persist an explicit cancellation before allowing a new turn.
          onDismiss: dismissPaymentReview
        } });
        if (isFullPageRef.current && voiceMode) setDockOpen(true);
      } else if (cancelPaymentDraft || drawer.paymentAddInitialSelection?.wrenPayment) {
        drawer.closePaymentAddDrawer();
      }
      setSelectedConversationTitle(title);
      setMessages((current) =>
        current.map((message) => {
          if (message.id === optimisticId) return { ...message, id: userMessageId || message.id };
          if (message.id === assistantPlaceholderId) return mapChatResponse(response);
          if (switchedConversationProperty && message.role === 'assistant' &&
            message.pendingConfirmation?.status?.toLowerCase() === 'pending') {
            return { ...message, pendingConfirmation: { ...message.pendingConfirmation, status: 'declined' } };
          }
          if (draftsDiscarded && message.pendingConfirmation?.status?.toLowerCase() === 'pending') {
            return { ...message, pendingConfirmation: { ...message.pendingConfirmation, status: 'declined' } };
          }
          if (isTenantMessageConfirmation(message.pendingConfirmation) &&
            message.pendingConfirmation.status?.toLowerCase() === 'pending') {
            return { ...message, pendingConfirmation: { ...message.pendingConfirmation, status: 'stale' } };
          }
          return message;
        })
      );
      const reusedNewConversation = conversationId == null &&
        Boolean(readField(response, 'conversationReused', 'ConversationReused'));
      if (reusedNewConversation) {
        await hydrateReusedConversation(serverConversationId, version, scopeRequest);
        if (selectionVersionRef.current !== version || !scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) return;
      }
      const route = resolveWrenAutoNavigation(readField(response, 'navigation', 'Navigation'), isFullPageRef.current);
      if (route) navigate(route);
      // The server owns both presentation de-duplication and timestamps. Updating this
      // shared list from the stream briefly showed the raw new title beside an existing
      // normalized title, then reordered it with the client clock.
      void mutateConversations();
      return voiceReply || (voiceMode ? 'My response is in the chat.' : undefined);
    } catch (error) {
      if (controller.signal.aborted) return;
      chatRequestAttemptRef.current.fail(requestAttempt);
      if (selectionVersionRef.current === version && scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) {
        const failure = errorMessage(error, 'I could not access your Property Peace data for that request. Please try again.');
        if (!cancelPaymentDraft) setInput((draft) => draft || prompt);
        setMessages((current) =>
          current.map((message) =>
            message.id === assistantPlaceholderId
              ? {
                  ...message,
                  id: `assistant-error-${Date.now()}`,
                  content: failure
                }
              : message
          )
        );
        if (voiceMode || cancelPaymentDraft) return failure;
      }
    } finally {
      if (streamAbortRef.current === controller) streamAbortRef.current = null;
      if (selectionVersionRef.current === version && scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) {
        setThinking(false);
      }
    }
  };

  const switchConversationScope = async (propertyId = null) => {
    const switchRequest = getWrenScopeSwitch({
      conversationId: conversationIdRef.current,
      currentPropertyId: activePropertyId,
      propertyId
    });
    if (switchRequest.kind === 'none') return;
    if (switchRequest.kind === 'local') {
      setActivePropertyId(switchRequest.propertyId);
      setResponseScopePropertyId(null);
      setHasResponseScope(false);
      return;
    }
    return handleSend(switchRequest.prompt);
  };

  const updateInput = (value) => {
    chatRequestAttemptRef.current.inputChanged(value);
    setInput(value);
  };

  const handleChecklistPhotoUpload = async (messageId, file) => {
    const latestMessage = messages.at(-1);
    const target = latestMessage?.id === messageId ? latestMessage.checklistPhoto : null;
    if (!file || !target || !aiRuntimeReady || !organizationId) throw new Error('This photo request is no longer open.');
    const version = selectionVersionRef.current;
    const requestScope = scopeGuardRef.current.capture(aiScope);
    const form = new FormData();
    form.append('file', file);
    const { data } = await axiosServices.post(`/api/Checklist/${target.checklistId}/items/${target.itemId}/upload-image`, form,
      { headers: { 'X-Organization-Id': String(organizationId) } });
    if (readField(data, 'success', 'Success') === false) throw new Error(readField(data, 'message', 'Message') || 'Photo could not be uploaded.');
    if (version !== selectionVersionRef.current || !scopeGuardRef.current.isCurrent(requestScope, currentScopeRef.current)) return;
    closeChecklistCamera(messageId);
    setMessages((current) => current.map((message) => message.id === messageId ? { ...message, checklistPhoto: null } : message));
    window.dispatchEvent(new CustomEvent(WREN_CHECKLIST_CHANGED_EVENT, {
      detail: { organizationId: String(organizationId), checklistId: target.checklistId, itemId: target.itemId }
    }));
    if (activePhotoMessageRef.current !== messageId) return;
    if (!voice.submitTranscript('photo uploaded')) await handleSend('photo uploaded');
  };

  const handleResolveConfirmation = async (messageId, confirmationId, confirm,
    paymentReview = drawer.paymentAddInitialSelection?.wrenPayment?.confirmationId === confirmationId) => {
    if (!aiRuntimeReady) return;
    const scopeRequest = scopeGuardRef.current.capture(aiScope);
    const version = selectionVersionRef.current;
    const isCurrentScope = () => scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current);
    const isCurrent = () => selectionVersionRef.current === version && isCurrentScope();
    if (!isCurrentScope()) return;
    const options = { headers: { 'X-Organization-Id': String(organizationId) } };
    setConfirmationLoading((current) => ({ ...current, [confirmationId]: true }));
    setConfirmationErrors((current) => ({ ...current, [confirmationId]: '' }));
    try {
      const response = unwrapData(
        await (confirm ? aiFollowUpAPI.confirmAction(confirmationId, options) : aiFollowUpAPI.declineAction(confirmationId, options))
      );
      if (!isCurrentScope()) return;
      const resultStatus = readField(response, 'status', 'Status');
      const status = resultStatus || (confirm ? 'Completed' : 'Declined');
      const resultMessage = readField(response, 'message', 'Message');
      const resultRoute = readMaintenanceResultRoute(response);
      const propertyRoute = readPropertyResultRoute(response);
      if (confirm && resultStatus?.toLowerCase() === 'completed' && resultRoute) {
        window.dispatchEvent(new CustomEvent(WREN_MAINTENANCE_CONFIRMED_EVENT, {
          detail: { organizationId: String(organizationId), maintenanceRequestId: resultRoute.split('/').at(-1) }
        }));
      }
      if (confirm && resultStatus?.toLowerCase() === 'completed' && propertyRoute) {
        window.dispatchEvent(new CustomEvent(WREN_PROPERTY_RENAMED_EVENT, {
          detail: { organizationId: String(organizationId), propertyId: matchPath('/landlord/property/:propertyId', propertyRoute.split('?')[0]).params.propertyId }
        }));
        void dispatch(getProperties(organizationId));
      }
      if (paymentReview && isCurrent() && ['completed', 'declined', 'cancelled'].includes(status.toLowerCase())) {
        drawer.closePaymentAddDrawer();
        if (confirm && resultStatus?.toLowerCase() === 'completed') drawer.notifyFinanceMutation();
      }
      if (!isCurrent()) return;
      if (status.toLowerCase() !== 'pending') void mutateConversations((current) => current, { revalidate: true });
      setMessages((current) =>
        current.map((message) =>
          message.id === messageId
            ? {
                ...message,
                content: resultMessage || message.content,
                pendingConfirmation: { ...message.pendingConfirmation, status, resultRoute: resultRoute ?? propertyRoute }
              }
            : message
        )
      );
      return resultMessage || null;
    } catch (error) {
      if (!isCurrent()) return;
      const message = errorMessage(error, `Could not ${confirm ? 'confirm' : 'cancel'} this action. Please try again.`);
      setConfirmationErrors((current) => ({
        ...current,
        [confirmationId]: message
      }));
      return message;
    } finally {
      if (isCurrent()) {
        setConfirmationLoading((current) => ({ ...current, [confirmationId]: false }));
      }
    }
  };


  const dataReady = !summaryLoading && !summaryError;
  const contextCounts = {
    properties: summaryProperties.length,
    tenants: getAICenterTenantCount(summary)
  };

  return (
    <WrenConversationContext.Provider value={{
      aiRuntimeReady, wrenReadiness, summaryLoading, summaryError, dataReady, contextCounts,
      selectedConversationId,
      messages, input, thinking, voice, voiceActive, chatSendBlocked, chatArchived, conversationLoading, conversationError, handleChecklistPhotoUpload,
      checklistCamera, requestChecklistCamera, requestChecklistCameraCapture, closeChecklistCamera,
      availableProperties, activePropertyId, propertyLabel, responseScopePropertyId, hasResponseScope, selectedScopeLabel, showFollowUpReplies,
      confirmationLoading, confirmationErrors, handleResolveConfirmation, handleSend, switchConversationScope, updateInput,
      startNewConversation, openDock, closeDock, dockOpen, dockUnavailable, pagePropertyLabel
    }}>
      {children}
    </WrenConversationContext.Provider>
  );
}
