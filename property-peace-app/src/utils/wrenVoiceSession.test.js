import assert from 'node:assert/strict';
import test from 'node:test';
import { createWrenVoiceSession } from './wrenVoiceSession.js';

const tick = () => new Promise((resolve) => setImmediate(resolve));

function fixture(submit, isCurrent = () => true) {
  let input;
  const states = [];
  const spoken = [];
  const muted = [];
  const session = createWrenVoiceSession({
    isCurrent,
    onState: (state) => states.push(state),
    submit,
    connect: async (events) => {
      input = events;
      return {
        setMuted: (value) => muted.push(value),
        speak: (text, { signal, onStart }) => new Promise((resolve) => {
          spoken.push({ text, signal, resolve });
          signal.addEventListener('abort', resolve, { once: true });
          onStart();
        })
      };
    }
  });
  return { session, states, spoken, muted, get input() { return input; } };
}

test('previews partial recognition and submits only the finalized transcript', async () => {
  const prompts = [];
  const state = fixture(async (prompt) => { prompts.push(prompt); });
  await state.session.start();

  state.input.onSpeechStart();
  state.input.onPartialTranscript(' Which units ');
  assert.equal(state.states.at(-1).partialTranscript, 'Which units');
  state.input.onPartialTranscript('Which units are behind');
  assert.equal(state.states.at(-1).partialTranscript, 'Which units are behind');
  assert.deepEqual(prompts, []);

  state.input.onTranscript('Which units are behind?');
  assert.equal(state.states.at(-1).partialTranscript, '');
  assert.deepEqual(prompts, ['Which units are behind?']);
  state.session.end();
});

test('clears the preview on no match and ignores callbacks from an old chat scope', async () => {
  const prompts = [];
  let isCurrent = true;
  const state = fixture(async (prompt) => { prompts.push(prompt); }, () => isCurrent);
  await state.session.start();

  state.input.onPartialTranscript('Unclear speech');
  state.input.onTranscript('');
  assert.equal(state.states.at(-1).partialTranscript, '');
  state.input.onPartialTranscript('Speech from the current chat');
  isCurrent = false;
  state.input.onPartialTranscript('Stale speech');
  state.input.onTranscript('Stale final.');
  assert.equal(state.states.at(-1).partialTranscript, 'Speech from the current chat');
  assert.deepEqual(prompts, []);

  state.session.end();
  assert.equal(state.states.at(-1).partialTranscript, '');
});

test('submits finalized speech and immediately interrupts the reply when the landlord speaks again', async () => {
  const prompts = [];
  const state = fixture(async (prompt) => {
    prompts.push(prompt);
    return prompts.length === 1 ? 'Two units owe $1,250. Which property?' : 'One unit at the selected property.';
  });
  const { session } = state;
  await session.start();
  const { input } = state;
  input.onSpeechStart();
  assert.deepEqual(prompts, []);
  input.onTranscript(' Which units are behind? ');
  await tick();
  assert.equal(state.states.at(-1).phase, 'speaking');
  assert.equal(state.spoken[0].text, 'Two units owe $1,250. Which property?');

  input.onSpeechStart();
  assert.equal(state.spoken[0].signal.aborted, true);
  assert.equal(state.states.at(-1).phase, 'listening');
  input.onTranscript('Just this property.');
  await tick();
  assert.deepEqual(prompts, ['Which units are behind?', 'Just this property.']);
  assert.equal(state.spoken[1].text, 'One unit at the selected property.');
  session.end();
  assert.equal(state.spoken[1].signal.aborted, true);
  assert.equal(input.signal.aborted, true);
});

test('queues a follow-up while Wren is thinking and skips stale speech', async () => {
  const prompts = [];
  let finishFirst;
  const state = fixture((prompt) => {
    prompts.push(prompt);
    return prompts.length === 1 ? new Promise((resolve) => { finishFirst = resolve; }) : Promise.resolve('Updated answer.');
  });
  await state.session.start();
  state.input.onTranscript('List maintenance requests.');
  state.input.onSpeechStart();
  state.input.onPartialTranscript('Only urgent');
  state.input.onTranscript('Only urgent ones.');
  assert.equal(state.states.at(-1).partialTranscript, '');
  assert.deepEqual(prompts, ['List maintenance requests.']);
  finishFirst('Here are all maintenance requests.');
  await tick();
  assert.deepEqual(prompts, ['List maintenance requests.', 'Only urgent ones.']);
  assert.deepEqual(state.spoken.map(({ text }) => text), ['Updated answer.']);
  state.session.end();
});

test('keeps distinct finalized turns separate while Wren is thinking', async () => {
  const prompts = [];
  let finishFirst;
  const state = fixture((prompt) => {
    prompts.push(prompt);
    return prompts.length === 1
      ? new Promise((resolve) => { finishFirst = resolve; })
      : Promise.resolve('Done.');
  });

  await state.session.start();
  state.input.onTranscript('Open Shannon House.');
  state.input.onTranscript('Show the latest lease.');
  finishFirst('Opening Shannon House.');
  await tick();

  assert.deepEqual(prompts, ['Open Shannon House.', 'Show the latest lease.']);
  state.session.end();
});

test('ignores captured speech after mute or end and releases a pending session', async () => {
  const prompts = [];
  let finish;
  const state = fixture((prompt) => {
    prompts.push(prompt);
    return new Promise((resolve) => { finish = resolve; });
  });
  await state.session.start();
  state.input.onPartialTranscript('Speech before mute');
  state.session.toggleMute();
  state.input.onSpeechStart();
  state.input.onPartialTranscript('Background conversation');
  state.input.onTranscript('Background conversation.');
  assert.equal(state.states.at(-1).partialTranscript, '');
  state.session.toggleMute();
  state.input.onTranscript('When is the lease up?');
  state.input.onPartialTranscript('Speech before end');
  state.session.end();
  state.input.onPartialTranscript('Stale microphone preview');
  state.input.onTranscript('Stale microphone callback.');
  finish('The lease ends June 30.');
  await tick();
  assert.deepEqual(state.muted, [true, false]);
  assert.deepEqual(prompts, ['When is the lease up?']);
  assert.equal(state.input.signal.aborted, true);
  assert.equal(state.states.at(-1).phase, 'idle');
  assert.equal(state.states.at(-1).partialTranscript, '');
  assert.deepEqual(state.spoken, []);
});

test('keeps a queued reply silent while the landlord is already speaking again', async () => {
  let finishFirst;
  const state = fixture((prompt) => prompt === 'First.'
    ? new Promise((resolve) => { finishFirst = resolve; })
    : Promise.resolve('Reply to the queued message.'));

  await state.session.start();
  state.input.onTranscript('First.');
  state.input.onTranscript('Queued.');
  state.input.onSpeechStart();
  finishFirst('First reply.');
  await tick();
  assert.deepEqual(state.spoken, []);
  state.session.end();
});

test('acknowledges and retries a turn deferred by an active conversation', async () => {
  const prompts = [];
  const state = fixture(async (prompt) => {
    prompts.push(prompt);
    return prompts.length === 1
      ? { deferred: true, reply: 'I’m still working on that. I’ll take this next.', retryAfterMs: 250 }
      : 'The current request has finished.';
  });

  await state.session.start();
  state.input.onTranscript('Show the next lease.');
  await tick();
  assert.deepEqual(prompts, ['Show the next lease.']);
  assert.equal(state.spoken[0].text, 'I’m still working on that. I’ll take this next.');

  state.spoken[0].resolve();
  await new Promise((resolve) => setTimeout(resolve, 275));
  await tick();
  assert.deepEqual(prompts, ['Show the next lease.', 'Show the next lease.']);
  assert.equal(state.spoken[1].text, 'The current request has finished.');
  state.session.end();
});

test('retries a deferred turn before sending a later finalized turn', async () => {
  const prompts = [];
  const state = fixture(async (prompt) => {
    prompts.push(prompt);
    if (prompts.length === 1) return { deferred: true, retryAfterMs: 250 };
    return 'Done.';
  });

  await state.session.start();
  state.input.onTranscript('Open Shannon House.');
  await tick();
  state.input.onTranscript('Show the latest lease.');
  state.spoken[0].resolve();
  await new Promise((resolve) => setTimeout(resolve, 275));
  await tick();

  assert.deepEqual(prompts, [
    'Open Shannon House.',
    'Open Shannon House.',
    'Show the latest lease.'
  ]);
  state.session.end();
});

test('does not retry a deferred turn after the voice session ends', async () => {
  const prompts = [];
  const state = fixture(async (prompt) => {
    prompts.push(prompt);
    return { deferred: true, reply: 'I’ll take this next.', retryAfterMs: 250 };
  });

  await state.session.start();
  state.input.onTranscript('Show the next lease.');
  await tick();
  state.session.end();
  await new Promise((resolve) => setTimeout(resolve, 275));
  assert.deepEqual(prompts, ['Show the next lease.']);
});

test('accepts a programmatically queued transcript only while voice remains active', async () => {
  const prompts = [];
  const state = fixture(async (prompt) => {
    prompts.push(prompt);
    return 'Checklist item updated.';
  });

  await state.session.start();
  assert.equal(state.session.submitTranscript('Ask about the kitchen sink.'), true);
  await tick();
  assert.deepEqual(prompts, ['Ask about the kitchen sink.']);
  state.session.end();
  assert.equal(state.session.submitTranscript('This should not send.'), false);
});
