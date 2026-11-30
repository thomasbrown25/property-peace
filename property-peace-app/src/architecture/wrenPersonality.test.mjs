import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

const srcRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = path.resolve(srcRoot, '..', '..');

const readRepoFile = (relativePath) => readFile(path.join(repoRoot, relativePath), 'utf8');

test('Wren model prompt defines a warm smart voice with restrained context-safe humor', async () => {
  const source = await readRepoFile('property-peace-api/Services/AICopilotService/AICopilotService.Chat.cs');

  assert.match(source, /warm and capable property-management assistant/i);
  assert.match(source, /trusted colleague/i);
  assert.match(source, /light, situational humor/i);
  assert.match(source, /never force a joke/i);
  assert.match(source, /emergenc(?:y|ies).*eviction.*financial hardship.*legal matters.*conflict.*safety.*sensitive tenant situations/is);
  assert.match(source, /never pretend to be human/i);
  assert.match(source, /acknowledge.*answer.*evidence/is);
});

test('Wren picks one conversational loading reply per message and skips the previous reply', async () => {
  const aiCenter = await readRepoFile('property-peace-app/src/pages/landlord/ai-center.jsx');
  const session = await readRepoFile('property-peace-app/src/contexts/WrenConversationContext.jsx');
  const controller = await readRepoFile('property-peace-api/Controllers/AICopilotController.cs');
  const replyList = session.match(/const LOADING_REPLIES = \[([\s\S]+?)\];/);
  assert.ok(replyList);
  const replies = [...replyList[1].matchAll(/'([^']+)'/g)].map((match) => match[1]);

  assert.ok(new Set(replies).size >= 5);
  assert.ok(replies.every((reply) => reply.length <= 32));
  assert.doesNotMatch(aiCenter, /Waiting for Wren's full response/i);
  assert.doesNotMatch(controller, /Understanding your request|Checking Property Peace data/i);
  assert.match(session, /LOADING_REPLIES\.filter\(\(reply\) => reply !== lastLoadingReplyRef\.current\)/);
  assert.match(session, /const loadingReply = loadingReplies\[Math\.floor\(Math\.random\(\) \* loadingReplies\.length\)\]/);
  assert.match(session, /lastLoadingReplyRef\.current = loadingReply/);
  assert.match(session, /id: assistantPlaceholderId, role: 'assistant', content: '', streaming: true, loadingReply/);
  assert.match(aiCenter, /message\.streaming && !message\.content[\s\S]*?\{message\.loadingReply\}/);
  assert.doesNotMatch(session, /event\.type === 'status'/);
});

test('Wren replies show answer text and overview cards without source citations', async () => {
  const [aiCenter, chatService] = await Promise.all([
    readRepoFile('property-peace-app/src/pages/landlord/ai-center.jsx'),
    readRepoFile('property-peace-api/Services/AICopilotService/AICopilotService.Chat.cs')
  ]);

  assert.match(aiCenter, /\{message\.content\}/);
  assert.match(aiCenter, /message\.metrics\.map/);
  assert.match(aiCenter, /message\.items\.map/);
  assert.doesNotMatch(aiCenter, /SourceLinks|mapWrenSource|message\.sources|>Sources</);
  assert.match(chatService, /Omit citations and source lists from the answer and its overview cards\./);
});

test('Wren replies share white left-aligned bubbles in the full and floating chats', async () => {
  const aiCenter = await readRepoFile('property-peace-app/src/pages/landlord/ai-center.jsx');
  const assistant = aiCenter.match(/function AssistantMessage\b[\s\S]*?(?=function UserMessage)/)?.[0] || '';

  assert.match(aiCenter, /<WrenChatBody compact \/>/);
  assert.match(aiCenter, /<WrenChatBody \/>/);
  assert.match(assistant, /width: 'fit-content',[\s\S]*?borderRadius: '18px 18px 18px 4px',[\s\S]*?bgcolor: 'common.white',\s*color: 'brand.forest'/);
  assert.match(assistant, /\{message\.loadingReply\}[\s\S]*?\{message\.content\}[\s\S]*?<\/Box>\s*\)\}[\s\S]*?message\.metrics\?\.length/);
});

test('Wren displays an optional topic-specific follow-up as a separate reply', async () => {
  const [aiCenter, chatService] = await Promise.all([
    readRepoFile('property-peace-app/src/pages/landlord/ai-center.jsx'),
    readRepoFile('property-peace-api/Services/AICopilotService/AICopilotService.Chat.cs')
  ]);

  assert.match(aiCenter, /message=\{message\}[\s\S]*?\{message\.followUpQuestion && \(\s*<AssistantMessage message=\{\{ content: message\.followUpQuestion \}\}/);
  assert.match(chatService, /one brief, topic-specific question when a useful read-only next step exists/);
  assert.match(chatService, /Avoid generic offers of help, repeating a previous offer/);
  const session = await readRepoFile('property-peace-app/src/contexts/WrenConversationContext.jsx');
  assert.match(session, /messages\.at\(-1\)\?\.followUpQuestion/);
  assert.match(aiCenter, /\['Yes', 'No'\]\.map\(\(reply\) =>/);
  assert.match(aiCenter, /event\.key === 'Tab'[\s\S]*?showFollowUpReplies\) \{[\s\S]*?fillFollowUpReply\('Yes'\)/);
});

test('Floating Wren keeps the transcript and voice controls in a simple chat window', async () => {
  const aiCenter = await readRepoFile('property-peace-app/src/pages/landlord/ai-center.jsx');

  assert.match(aiCenter, /\{!compact && <FloatingWren placement="reply" \/>\}/);
  assert.match(aiCenter, /!compact && messages\.length === 0 \? \([\s\S]*?<FloatingWren placement="welcome"/);
  assert.match(aiCenter, /const showFollowUpReplies = !compact && hasFollowUpReplies/);
  assert.match(aiCenter, /\{!compact && \(\s*<Box[\s\S]*?aria-label=\{`Property scope: \$\{selectedScopeLabel\}`\}/);
  assert.match(aiCenter, /const partialTranscript = compact \? voice\.partialTranscript : ''/);
  assert.match(aiCenter, /aria-label="Live transcription"[\s\S]*?<UserMessage message=\{\{ content: partialTranscript \}\} compact/);
  assert.match(aiCenter, /messages\.map\(\(message\)[\s\S]*?onClick=\{voiceActive \? voice\.end : voice\.start\}/);
});
