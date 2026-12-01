import { useCallback, useEffect, useRef, useState } from 'react';
import { connectWrenVoice, speakWrenText, supportsWrenVoice } from 'api/wrenVoice';
import { createWrenVoiceSession, idleWrenVoice } from 'utils/wrenVoiceSession';

export default function useWrenVoice({ enabled, greetingEnabled, contextKey, organizationId, onTurn }) {
  const [state, setState] = useState(idleWrenVoice);
  const sessionRef = useRef(null);
  const sessionContextKeyRef = useRef(null);
  const greetingRef = useRef(null);
  const contextRef = useRef(null);
  contextRef.current = { enabled, contextKey, onTurn };

  const stopGreeting = useCallback(() => {
    greetingRef.current?.abort();
    greetingRef.current = null;
  }, []);

  const endSession = useCallback(() => {
    sessionRef.current?.end();
    setState(idleWrenVoice);
  }, []);

  const end = useCallback(() => {
    stopGreeting();
    endSession();
  }, [stopGreeting, endSession]);

  useEffect(() => {
    endSession();
  }, [enabled, contextKey, endSession]);

  useEffect(() => {
    if (!greetingEnabled) stopGreeting();
  }, [greetingEnabled, stopGreeting]);

  useEffect(() => {
    const stopWhenHidden = () => {
      if (document.hidden) end();
    };
    document.addEventListener('visibilitychange', stopWhenHidden);
    window.addEventListener('pagehide', end);
    return () => {
      document.removeEventListener('visibilitychange', stopWhenHidden);
      window.removeEventListener('pagehide', end);
      stopGreeting();
      const session = sessionRef.current;
      sessionRef.current = null;
      session?.end();
    };
  }, [end, stopGreeting]);

  const speakGreeting = (text) => {
    if (!greetingEnabled || document.hidden) return;
    stopGreeting();
    const controller = new AbortController();
    greetingRef.current = controller;
    void speakWrenText({ text, organizationId, signal: controller.signal })
      .catch(() => { /* The greeting is already visible in chat. */ })
      .finally(() => {
        if (greetingRef.current === controller) greetingRef.current = null;
      });
  };

  const start = () => {
    if (!enabled || sessionRef.current || document.hidden) return;
    stopGreeting();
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
  return {
    ...state,
    partialTranscript,
    start,
    end,
    speakGreeting,
    toggleMute: () => sessionRef.current?.toggleMute(),
    submitTranscript: (text) => sessionRef.current?.submitTranscript(text) === true
  };
}
