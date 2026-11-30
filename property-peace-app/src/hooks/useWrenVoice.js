import { useCallback, useEffect, useRef, useState } from 'react';
import { connectWrenVoice, supportsWrenVoice } from 'api/wrenVoice';
import { createWrenVoiceSession, idleWrenVoice } from 'utils/wrenVoiceSession';

export default function useWrenVoice({ enabled, contextKey, organizationId, onTurn }) {
  const [state, setState] = useState(idleWrenVoice);
  const sessionRef = useRef(null);
  const sessionContextKeyRef = useRef(null);
  const contextRef = useRef(null);
  contextRef.current = { enabled, contextKey, onTurn };

  const end = useCallback(() => {
    sessionRef.current?.end();
    setState(idleWrenVoice);
  }, []);

  useEffect(() => {
    end();
  }, [enabled, contextKey, end]);

  useEffect(() => {
    const stopWhenHidden = () => {
      if (document.hidden) end();
    };
    document.addEventListener('visibilitychange', stopWhenHidden);
    window.addEventListener('pagehide', end);
    return () => {
      document.removeEventListener('visibilitychange', stopWhenHidden);
      window.removeEventListener('pagehide', end);
      const session = sessionRef.current;
      sessionRef.current = null;
      session?.end();
    };
  }, [end]);

  const start = () => {
    if (!enabled || sessionRef.current || document.hidden) return;
    if (!supportsWrenVoice()) {
      setState({ ...idleWrenVoice, error: 'Voice needs a browser with microphone access over a secure connection.' });
      return;
    }
    const session = createWrenVoiceSession({
      connect: (options) => connectWrenVoice({ organizationId, ...options }),
      submit: (transcript) => contextRef.current.onTurn(transcript),
      isCurrent: () => sessionRef.current === session && contextRef.current.enabled && contextRef.current.contextKey === contextKey,
      onState: (next) => {
        if (sessionRef.current !== session) return;
        if (next.phase === 'idle') sessionRef.current = null;
        setState(next);
      }
    });
    sessionRef.current = session;
    sessionContextKeyRef.current = contextKey;
    void session.start();
  };

  const partialTranscript = enabled && sessionContextKeyRef.current === contextKey ? state.partialTranscript : '';
  return { ...state, partialTranscript, start, end, toggleMute: () => sessionRef.current?.toggleMute() };
}
