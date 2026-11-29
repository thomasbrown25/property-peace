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
  const controller = await readRepoFile('property-peace-api/Controllers/AICopilotController.cs');
  const replyList = aiCenter.match(/const LOADING_REPLIES = \[([\s\S]+?)\];/);
  assert.ok(replyList);
  const replies = [...replyList[1].matchAll(/'([^']+)'/g)].map((match) => match[1]);

  assert.ok(new Set(replies).size >= 5);
  assert.ok(replies.every((reply) => reply.length <= 32));
  assert.doesNotMatch(aiCenter, /Waiting for Wren's full response/i);
  assert.doesNotMatch(controller, /Understanding your request|Checking Property Peace data/i);
  assert.match(aiCenter, /LOADING_REPLIES\.filter\(\(reply\) => reply !== lastLoadingReplyRef\.current\)/);
  assert.match(aiCenter, /const loadingReply = loadingReplies\[Math\.floor\(Math\.random\(\) \* loadingReplies\.length\)\]/);
  assert.match(aiCenter, /lastLoadingReplyRef\.current = loadingReply/);
  assert.match(aiCenter, /id: assistantPlaceholderId, role: 'assistant', content: '', streaming: true, loadingReply/);
  assert.match(aiCenter, /message\.streaming && !message\.content[\s\S]*?\{message\.loadingReply\}/);
  assert.doesNotMatch(aiCenter, /event\.type === 'status'/);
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

test('Wren displays an optional topic-specific follow-up as a separate reply', async () => {
  const [aiCenter, chatService] = await Promise.all([
    readRepoFile('property-peace-app/src/pages/landlord/ai-center.jsx'),
    readRepoFile('property-peace-api/Services/AICopilotService/AICopilotService.Chat.cs')
  ]);

  assert.match(aiCenter, /message=\{message\}[\s\S]*?\{message\.followUpQuestion && \(\s*<AssistantMessage message=\{\{ content: message\.followUpQuestion \}\}/);
  assert.match(chatService, /one brief, topic-specific question when a useful read-only next step exists/);
  assert.match(chatService, /Avoid generic offers of help, repeating a previous offer/);
  assert.match(aiCenter, /messages\.at\(-1\)\?\.followUpQuestion/);
  assert.match(aiCenter, /\['Yes', 'No'\]\.map\(\(reply\) =>/);
  assert.match(aiCenter, /event\.key === 'Tab'[\s\S]*?showFollowUpReplies\) \{[\s\S]*?fillFollowUpReply\('Yes'\)/);
});
