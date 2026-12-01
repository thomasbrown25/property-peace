export const idleWrenVoice = { phase: 'idle', muted: false, error: '', partialTranscript: '' };

export function createWrenVoiceSession({ connect, submit, isCurrent, onState }) {
  const lifetime = new AbortController();
  let connection;
  let playback;
  let pendingTurns = [];
  let retryTimer = null;
  let processing = false;
  let revision = 0;
  let muted = false;
  let error = '';
  let phase = 'idle';
  let partialTranscript = '';

  const active = () => !lifetime.signal.aborted && isCurrent();
  const publish = (nextPhase) => {
    phase = nextPhase;
    onState({ phase, muted, error, partialTranscript });
  };

  const interrupt = () => {
    revision += 1;
    playback?.abort();
    playback = null;
  };

  const cancelRetry = () => {
    if (retryTimer) clearTimeout(retryTimer);
    retryTimer = null;
  };

  const retryPending = (delay = 750) => {
    cancelRetry();
    if (!active() || muted || !pendingTurns.length) return;
    retryTimer = setTimeout(() => {
      retryTimer = null;
      void submitPending();
    }, delay);
  };

  const end = (message = '') => {
    if (lifetime.signal.aborted) return;
    interrupt();
    lifetime.abort();
    cancelRetry();
    pendingTurns = [];
    partialTranscript = '';
    onState({ ...idleWrenVoice, error: message });
  };

  const play = async (reply) => {
    const audio = new AbortController();
    playback = audio;
    try {
      await connection.speak(reply, {
        signal: audio.signal,
        onStart: () => {
          if (active() && playback === audio) publish('speaking');
        }
      });
    } catch {
      if (active() && !audio.signal.aborted) error = 'Audio could not play. Wren’s reply is in the chat.';
    } finally {
      if (active() && playback === audio) {
        playback = null;
        publish('listening');
      }
    }
  };

  const submitPending = async () => {
    if (!active() || !connection || muted || processing || !pendingTurns.length) return;
    const turn = pendingTurns[0];
    const { transcript, revision: currentRevision } = turn;
    processing = true;
    error = '';
    publish('thinking');

    let result;
    try {
      result = await submit(transcript);
    } catch {
      if (active()) error = 'Could not send your voice message. Please try again.';
    } finally {
      processing = false;
    }
    if (!active()) return;
    if (result && typeof result === 'object' && result.deferred === true) {
      const deferredSince = turn.deferredSince || Date.now();
      if (Date.now() - deferredSince >= 30000) {
        error = 'Wren could not take that voice request before the previous action finished. Please say it again.';
        if (revision === currentRevision) {
          void play(error);
        } else {
          publish('listening');
        }
        return;
      }

      const acknowledgement = typeof result.reply === 'string' && result.reply.trim()
        ? result.reply.trim()
        : 'I’m still working on that. I’ll take this next.';
      const retryTurn = {
        ...turn,
        deferredSince,
        acknowledged: true
      };
      pendingTurns[0] = retryTurn;

      const retryAfterMs = Number.isFinite(result.retryAfterMs)
        ? Math.max(250, result.retryAfterMs)
        : 750;
      if (!turn.acknowledged && revision === currentRevision) {
        void play(acknowledgement).finally(() => retryPending(retryAfterMs));
      } else {
        publish('listening');
        retryPending(retryAfterMs);
      }
      return;
    }
    pendingTurns.shift();
    if (pendingTurns.length) {
      void submitPending();
    } else if (result && revision === currentRevision) {
      void play(result);
    } else {
      publish('listening');
    }
  };

  const submitTranscript = (value) => {
    if (!active() || muted) return false;
    const transcript = typeof value === 'string' ? value.trim() : '';
    if (!transcript) return false;
    interrupt();
    pendingTurns.push({ transcript, revision });
    void submitPending();
    return true;
  };

  const start = async () => {
    publish('connecting');
    try {
      connection = await connect({
        signal: lifetime.signal,
        onSpeechStart: () => {
          if (!active() || muted) return;
          partialTranscript = '';
          interrupt();
          publish(processing ? 'thinking' : 'listening');
        },
        onPartialTranscript: (value) => {
          if (!active() || muted) return;
          const transcript = value.trim();
          if (transcript === partialTranscript) return;
          partialTranscript = transcript;
          publish(phase);
        },
        onTranscript: (value) => {
          if (!active() || muted) return;
          if (partialTranscript) {
            partialTranscript = '';
            publish(phase);
          }
          submitTranscript(value);
        },
        onError: (message) => {
          if (active()) end(message);
        }
      });
      if (!active()) {
        end();
        return;
      }
      publish('listening');
      void submitPending();
    } catch (cause) {
      if (!active()) return;
      if (cause.name === 'NotAllowedError' || cause.name === 'SecurityError') {
        end('Allow microphone access in your browser to talk to Wren.');
      } else if (cause.name === 'NotFoundError' || cause.name === 'NotReadableError') {
        end('Could not access a microphone. Check your microphone and try again.');
      } else {
        end(cause.message || 'Could not start Wren voice. Please try again.');
      }
    }
  };

  const toggleMute = () => {
    if (!active() || !connection) return;
    muted = !muted;
    if (muted) {
      cancelRetry();
      pendingTurns = [];
      partialTranscript = '';
    }
    connection.setMuted(muted);
    publish(phase);
  };

  return { start, end, toggleMute, submitTranscript };
}
