import { createContext, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { matchPath, useLocation, useNavigate } from 'react-router-dom';
import { useSelector } from 'react-redux';
import { aiFollowUpAPI } from 'api';
import { useOrganization } from 'contexts/OrganizationContext';
import useAuth from 'hooks/useAuth';
import useFeatureReadiness from 'hooks/useFeatureReadiness';
import useOrganizationSummary from 'hooks/useOrganizationSummary';
import { isSubscriptionPaused, useSubscriptionStatus } from 'hooks/useSubscription';
import useWrenConversations from 'hooks/useWrenConversations';
import useWrenVoice from 'hooks/useWrenVoice';
import { selectProperties, selectPropertiesOrganizationId } from 'store/property/property.selector';
import {
  createAICenterScopeGuard,
  getCurrentOrganizationId,
  isAICenterRuntimeReady,
  isAICenterScopeEligible,
  makeAICenterScope
} from 'utils/aiCenterScope';
import { FEATURE_KEYS } from 'utils/featureReadiness';
import { createWrenChatRequestAttempt } from 'utils/wrenChatRequestAttempt';
import { getWrenNewChatGreeting, sortWrenConversationsMostRecentFirst } from 'utils/wrenConversations';
import { hasWrenDisplayValue, isZeroWrenMetricValue } from 'utils/wrenMetricValue';
import { resolveWrenAutoNavigation } from 'utils/wrenNavigation';

const WrenConversationContext = createContext(null);
export const WREN_MAINTENANCE_CONFIRMED_EVENT = 'wren-maintenance-confirmed';
const emptyArray = [];
const propertyRoutePatterns = [
  '/landlord/property/:propertyId/*',
  '/landlord/property-activity/:propertyId',
  '/landlord/checklists/property/:propertyId/*',
  '/landlord/inspection/:propertyId/*'
];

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

const readMaintenanceResultRoute = (value) => {
  const route = readField(value, 'resultRoute', 'ResultRoute');
  return typeof route === 'string' && /^\/landlord\/maintenance\/\d+$/.test(route) ? route : null;
};

const mapConfirmation = (value) => {
  if (!value) return null;
  return {
    id: readField(value, 'id', 'Id'),
    actionLabel: readField(value, 'actionLabel', 'ActionLabel') || 'Wren AI action',
    prompt: readField(value, 'prompt', 'Prompt') || 'Please confirm this action.',
    status: readField(value, 'status', 'Status') || 'Pending',
    expiresAt: readField(value, 'expiresAt', 'ExpiresAt'),
    resultRoute: readMaintenanceResultRoute(value)
  };
};

const mapMessage = (value) => {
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
    role: String(readField(value, 'role', 'Role') || 'assistant').toLowerCase(),
    content: readField(value, 'content', 'Content') || '',
    followUpQuestion: readField(value, 'followUpQuestion', 'FollowUpQuestion'),
    createdAt: readField(value, 'createdAt', 'CreatedAt'),
    tool: hasDetails && activityLabel && activityStatus
      ? { label: activityLabel, status: activityStatus }
      : null,
    metrics: hasDetails ? metrics : [],
    items,
    pendingConfirmation: mapConfirmation(readField(value, 'pendingConfirmation', 'PendingConfirmation'))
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
    pendingConfirmation: readField(value, 'pendingConfirmation', 'PendingConfirmation')
  });

const errorMessage = (error, fallback) =>
  readField(error, 'message', 'Message') || readField(error?.response?.data, 'message', 'Message') || fallback;

export function WrenConversationProvider({ children }) {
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

  const selectionVersionRef = useRef(0);
  const initialSelectionPendingRef = useRef(false);
  const scopeGuardRef = useRef(createAICenterScopeGuard());
  const lastLoadingReplyRef = useRef(null);
  const streamAbortRef = useRef(null);
  const chatRequestAttemptRef = useRef(createWrenChatRequestAttempt());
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
  const [selectedArchived, setSelectedArchived] = useState(false);
  const [conversationLoading, setConversationLoading] = useState(false);
  const [conversationError, setConversationError] = useState('');
  const [confirmationLoading, setConfirmationLoading] = useState({});
  const [confirmationErrors, setConfirmationErrors] = useState({});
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
  const chatUnavailable = !aiRuntimeReady || !wrenReadiness.canInvoke || conversationLoading || chatArchived || Boolean(conversationError) || routeSelectionPending;
  const chatSendBlocked = chatUnavailable || thinking;
  const voice = useWrenVoice({
    enabled: !chatUnavailable && !summaryLoading,
    greetingEnabled: !isFullPage && dockOpen && aiScopeEligible,
    contextKey: aiRuntime.generation,
    organizationId,
    onTurn: (transcript) => handleSend(transcript, { voiceMode: true })
  });
  const voiceActive = voice.phase !== 'idle';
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
  const propertyLabel = readField(activeProperty, 'name', 'Name') || readField(activeProperty, 'streetAddress', 'StreetAddress')
    || readField(activeProperty, 'address', 'Address');
  const pageProperty = availableProperties.find((property) => String(readField(property, 'id', 'Id')) === pagePropertyId);
  const pagePropertyLabel = readField(pageProperty, 'name', 'Name') || readField(pageProperty, 'streetAddress', 'StreetAddress');
  const selectedScopeLabel = propertyLabel
    || (availableProperties.length === 1
      ? readField(availableProperties[0], 'name', 'Name')
        || readField(availableProperties[0], 'streetAddress', 'StreetAddress')
        || readField(availableProperties[0], 'address', 'Address')
      : 'All properties');
  const clearConversation = ({ id = null, propertyId = null } = {}) => {
    voice.end();
    initialSelectionPendingRef.current = false;
    selectionVersionRef.current += 1;
    streamAbortRef.current?.abort();
    streamAbortRef.current = null;
    chatRequestAttemptRef.current.reset();
    setMessages([]);
    setInput('');
    setThinking(false);
    selectConversationId(id);
    setSelectedConversationTitle(null);
    setActivePropertyId(propertyId);
    setSelectedArchived(false);
    setConversationLoading(id != null);
    setConversationError('');
    setConfirmationLoading({});
    setConfirmationErrors({});
  };

  const startNewConversation = (propertyId = null) => {
    if (isFullPage) {
      const propertyQuery = propertyId == null ? '' : `&propertyId=${encodeURIComponent(propertyId)}`;
      navigate(`/landlord/ai-center?new=1${propertyQuery}`, { replace: selectedConversationId == null });
      return;
    }
    clearConversation({ propertyId });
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
      if (readField(response, 'isArchived', 'IsArchived')) setSelectedArchived(true);
      setMessages(asArray(readField(response, 'messages', 'Messages')).map(mapMessage));
    } catch (error) {
      if (selectionVersionRef.current !== version || !scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) return;
      setConversationError(errorMessage(error, 'Could not load this conversation. Please try again.'));
    } finally {
      if (selectionVersionRef.current === version && scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) {
        setConversationLoading(false);
      }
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
    if (startsNewChat) clearConversation({ propertyId: requestedPropertyId });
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

  const handleSend = async (suggestedPrompt, { voiceMode = false } = {}) => {
    const prompt = (suggestedPrompt ?? input).trim();
    if (!prompt || chatUnavailable || streamAbortRef.current) return;
    initialSelectionPendingRef.current = false;
    if (!voiceMode) voice.end();

    const scopeRequest = scopeGuardRef.current.capture(aiScope);
    const version = selectionVersionRef.current;
    const conversationId = conversationIdRef.current;
    const contextPropertyId = activePropertyId == null && pageProperty ? pagePropertyId : null;
    const requestAttempt = chatRequestAttemptRef.current.begin({
      message: prompt,
      conversationId,
      scopeKey: JSON.stringify([aiScope.scopeKey, activePropertyId, contextPropertyId, pageMaintenanceRequestId])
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
        propertyId: conversationId == null ? activePropertyId : null,
        contextPropertyId,
        contextMaintenanceRequestId: pageMaintenanceRequestId,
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
      const serverConversationId = readField(response, 'conversationId', 'ConversationId');
      const title = readField(response, 'conversationTitle', 'ConversationTitle') || conversationTitle || 'Untitled conversation';
      const userMessageId = readField(response, 'userMessageId', 'UserMessageId');
      selectConversationId(serverConversationId);
      setSelectedConversationTitle(title);
      setMessages((current) =>
        current.map((message) => {
          if (message.id === optimisticId) return { ...message, id: userMessageId || message.id };
          if (message.id === assistantPlaceholderId) return mapChatResponse(response);
          return message;
        })
      );
      const route = resolveWrenAutoNavigation(readField(response, 'navigation', 'Navigation'), isFullPageRef.current);
      if (route) navigate(route);
      void mutateConversations((current = []) => {
        const existing = current.find((item) => readField(item, 'id', 'Id') === serverConversationId) || {};
        const next = {
          ...existing,
          id: serverConversationId,
          propertyId: activePropertyId,
          title,
          updatedAt: new Date().toISOString(),
          lastMessagePreview: readField(response, 'content', 'Content') || prompt
        };
        return sortWrenConversationsMostRecentFirst([
          next,
          ...current.filter((item) => readField(item, 'id', 'Id') !== serverConversationId)
        ]);
      });
      return voiceReply;
    } catch (error) {
      if (controller.signal.aborted) return;
      chatRequestAttemptRef.current.fail(requestAttempt);
      if (selectionVersionRef.current === version && scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) {
        setInput((draft) => draft || prompt);
        setMessages((current) =>
          current.map((message) =>
            message.id === assistantPlaceholderId
              ? {
                  ...message,
                  id: `assistant-error-${Date.now()}`,
                  content: errorMessage(error, 'I could not access your Property Peace data for that request. Please try again.')
                }
              : message
          )
        );
      }
    } finally {
      if (streamAbortRef.current === controller) streamAbortRef.current = null;
      if (selectionVersionRef.current === version && scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current)) {
        setThinking(false);
      }
    }
  };

  const updateInput = (value) => {
    chatRequestAttemptRef.current.inputChanged(value);
    setInput(value);
  };

  const handleResolveConfirmation = async (messageId, confirmationId, confirm) => {
    if (!aiRuntimeReady) return;
    const scopeRequest = scopeGuardRef.current.capture(aiScope);
    const version = selectionVersionRef.current;
    const isCurrentScope = () => scopeGuardRef.current.isCurrent(scopeRequest, currentScopeRef.current);
    const isCurrent = () => selectionVersionRef.current === version && isCurrentScope();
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
      if (confirm && resultStatus?.toLowerCase() === 'completed' && resultRoute) {
        window.dispatchEvent(new CustomEvent(WREN_MAINTENANCE_CONFIRMED_EVENT, {
          detail: { organizationId: String(organizationId), maintenanceRequestId: resultRoute.split('/').at(-1) }
        }));
      }
      if (!isCurrent()) return;
      setMessages((current) =>
        current.map((message) =>
          message.id === messageId
            ? {
                ...message,
                content: resultMessage || message.content,
                pendingConfirmation: { ...message.pendingConfirmation, status, resultRoute }
              }
            : message
        )
      );
    } catch (error) {
      if (!isCurrent()) return;
      setConfirmationErrors((current) => ({
        ...current,
        [confirmationId]: errorMessage(error, `Could not ${confirm ? 'confirm' : 'cancel'} this action. Please try again.`)
      }));
    } finally {
      if (isCurrent()) {
        setConfirmationLoading((current) => ({ ...current, [confirmationId]: false }));
      }
    }
  };


  const dataReady = !summaryLoading && !summaryError;
  const contextCounts = {
    properties: summaryProperties.length,
    tenants: asArray(readField(summary, 'tenants', 'Tenants')).length
  };

  return (
    <WrenConversationContext.Provider value={{
      aiRuntimeReady, wrenReadiness, summaryLoading, summaryError, dataReady, contextCounts,
      messages, input, thinking, voice, voiceActive, chatSendBlocked, chatArchived, conversationLoading, conversationError,
      availableProperties, activePropertyId, propertyLabel, selectedScopeLabel, showFollowUpReplies,
      confirmationLoading, confirmationErrors, handleResolveConfirmation, handleSend, updateInput,
      startNewConversation, openDock, closeDock, dockOpen, dockUnavailable, pagePropertyLabel
    }}>
      {children}
    </WrenConversationContext.Provider>
  );
}
