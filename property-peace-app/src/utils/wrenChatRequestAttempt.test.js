import assert from 'node:assert/strict';
import test from 'node:test';

import { AIFollowUpAPI } from '../../../shared/api/aiFollowUp.js';

const attemptModule = await import('./wrenChatRequestAttempt.js').catch(() => ({}));
const createWrenChatRequestAttempt = attemptModule.createWrenChatRequestAttempt;

function makeTracker() {
  let sequence = 0;
  return createWrenChatRequestAttempt(() => `request-${++sequence}`);
}

test('chat and streaming requests include the caller-owned clientRequestId', async () => {
  const calls = [];
  const api = new AIFollowUpAPI({
    post: async (url, body) => calls.push({ kind: 'post', url, body }),
    streamNdjson: async (url, body, options) => calls.push({ kind: 'stream', url, body, options })
  });

  await api.chat('Portfolio status', 41, 'request-chat-1');
  const streamOptions = { signal: 'signal' };
  await api.streamChat('Rent status', 42, 'request-stream-1', streamOptions);
  await api.streamChat('Rent status', null, 'request-property-1', { ...streamOptions, propertyId: '8' });
  await api.streamChat('Rent status', null, 'request-fresh-1', { ...streamOptions, forceNewConversation: true });

  assert.deepEqual(calls, [
    {
      kind: 'post',
      url: '/api/ai-copilot/chat',
      body: { message: 'Portfolio status', conversationId: 41, clientRequestId: 'request-chat-1' }
    },
    {
      kind: 'stream',
      url: '/api/ai-copilot/chat/stream',
      body: { message: 'Rent status', conversationId: 42, clientRequestId: 'request-stream-1' },
      options: streamOptions
    },
    {
      kind: 'stream',
      url: '/api/ai-copilot/chat/stream',
      body: { message: 'Rent status', clientRequestId: 'request-property-1', propertyId: '8' },
      options: streamOptions
    },
    {
      kind: 'stream',
      url: '/api/ai-copilot/chat/stream',
      body: { message: 'Rent status', clientRequestId: 'request-fresh-1', forceNewConversation: true },
      options: streamOptions
    }
  ]);
});

test('Wren sends the current maintenance request as optional context for text and voice turns', async () => {
  const requests = [];
  const api = new AIFollowUpAPI({
    post: async (url, body) => requests.push({ url, body }),
    streamNdjson: async (url, body, options) => requests.push({ url, body, options })
  });
  const contextMaintenanceRequestId = '9007199254740993';
  const message = 'Which property is this for?';

  await api.chat(message, 42, 'maintenance-text', { contextMaintenanceRequestId });
  await api.streamChat(message, 42, 'maintenance-voice', { contextMaintenanceRequestId, organizationId: 3, voiceMode: true });
  await api.streamChat(message, 42, 'after-navigation', { contextMaintenanceRequestId: null, contextPropertyId: '8', organizationId: 3 });

  assert.deepEqual(requests, [
    { url: '/api/ai-copilot/chat', body: { message, conversationId: 42, clientRequestId: 'maintenance-text', contextMaintenanceRequestId } },
    {
      url: '/api/ai-copilot/chat/stream',
      body: { message, conversationId: 42, clientRequestId: 'maintenance-voice', contextMaintenanceRequestId, voiceMode: true },
      options: { organizationId: 3 }
    },
    {
      url: '/api/ai-copilot/chat/stream',
      body: { message, conversationId: 42, clientRequestId: 'after-navigation', contextPropertyId: '8' },
      options: { organizationId: 3 }
    }
  ]);
});

test('AI Center request attempt API is available to browser code', () => {
  assert.equal(typeof createWrenChatRequestAttempt, 'function');
});

test('identical in-flight and failed attempts retain one clientRequestId', () => {
  const tracker = makeTracker();
  const context = { message: 'Rent status', conversationId: 42, scopeKey: 'user-1:org-2' };

  const first = tracker.begin(context);
  const whileInFlight = tracker.begin(context);
  tracker.fail(first);
  const retry = tracker.begin(context);

  assert.equal(whileInFlight.clientRequestId, first.clientRequestId);
  assert.equal(retry.clientRequestId, first.clientRequestId);
});

test('success clears the completed request attempt', () => {
  const tracker = makeTracker();
  const context = { message: 'Rent status', conversationId: 42, scopeKey: 'user-1:org-2' };
  const first = tracker.begin(context);

  tracker.succeed(first);

  assert.notEqual(tracker.begin(context).clientRequestId, first.clientRequestId);
});

test('input or conversation scope changes clear a retained failed attempt', () => {
  const tracker = makeTracker();
  const context = { message: 'Rent status', conversationId: 42, scopeKey: 'user-1:org-2' };
  const first = tracker.begin(context);
  tracker.fail(first);

  tracker.inputChanged('Different question');
  const afterInputChange = tracker.begin(context);
  tracker.fail(afterInputChange);
  tracker.contextChanged({ conversationId: 99, scopeKey: context.scopeKey });
  const afterConversationChange = tracker.begin(context);
  tracker.fail(afterConversationChange);
  tracker.contextChanged({ conversationId: context.conversationId, scopeKey: 'user-1:org-3' });

  assert.notEqual(afterInputChange.clientRequestId, first.clientRequestId);
  assert.notEqual(afterConversationChange.clientRequestId, afterInputChange.clientRequestId);
  assert.notEqual(tracker.begin(context).clientRequestId, afterConversationChange.clientRequestId);
});
