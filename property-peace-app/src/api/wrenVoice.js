import axiosServices from 'utils/axios';
import processorUrl from 'microsoft-cognitiveservices-speech-sdk/distrib/lib/src/common.browser/speech-processor.js?url&no-inline';

const audioContextClass = () => window.AudioContext || window.webkitAudioContext;
export const supportsWrenVoice = () => Boolean(navigator.mediaDevices?.getUserMedia && audioContextClass());

async function requestSpeechSession(organizationId, signal) {
  try {
    const { data } = await axiosServices.post('/api/ai-copilot/voice/session', null, {
      signal,
      headers: { 'X-Organization-Id': String(organizationId) }
    });
    if (data?.data?.token && data.data.region) return data.data;
  } catch (error) {
    if (error.status === 503 && error.message) throw new Error(error.message);
  }
  throw new Error('Could not connect to Wren voice. Please try again.');
}

function createSynthesisConfig(sdk, session) {
  const config = sdk.SpeechConfig.fromAuthorizationToken(session.token, session.region);
  config.speechSynthesisVoiceName = 'en-US-JennyNeural';
  config.speechSynthesisOutputFormat = sdk.SpeechSynthesisOutputFormat.Raw24Khz16BitMonoPcm;
  return config;
}

function playSpeech(sdk, config, context, text, { signal, onStart }) {
  return new Promise((resolve, reject) => {
    if (signal.aborted) {
      resolve();
      return;
    }
    const synthesizer = new sdk.SpeechSynthesizer(config, null);
    const sources = new Set();
    let nextStart = 0;
    let complete = false;
    let finished = false;

    const finish = (error) => {
      if (finished) return;
      finished = true;
      signal.removeEventListener('abort', abort);
      for (const source of sources) {
        source.stop();
        source.disconnect();
      }
      sources.clear();
      synthesizer.close();
      if (error) reject(error);
      else resolve();
    };
    const abort = () => finish();
    signal.addEventListener('abort', abort, { once: true });

    synthesizer.synthesizing = (_, event) => {
      if (finished) return;
      try {
        const samples = new Int16Array(event.result.audioData);
        if (!samples.length) return;
        const audio = context.createBuffer(1, samples.length, 24_000);
        const channel = audio.getChannelData(0);
        for (let i = 0; i < samples.length; i += 1) channel[i] = samples[i] / 32_768;
        const source = context.createBufferSource();
        source.buffer = audio;
        source.connect(context.destination);
        source.onended = () => {
          source.disconnect();
          sources.delete(source);
          if (complete && !sources.size) finish();
        };
        const startsAt = Math.max(context.currentTime, nextStart);
        source.start(startsAt);
        sources.add(source);
        if (!nextStart) onStart?.();
        nextStart = startsAt + audio.duration;
      } catch {
        finish(new Error('Could not play the Wren audio reply.'));
      }
    };
    synthesizer.speakTextAsync(text, (result) => {
      complete = true;
      if (result.reason !== sdk.ResultReason.SynthesizingAudioCompleted) finish(new Error('Could not synthesize a Wren reply.'));
      else if (!sources.size) finish();
    }, () => finish(new Error('Could not synthesize a Wren reply.')));
  });
}

export async function speakWrenText({ organizationId, text, signal }) {
  const AudioContext = audioContextClass();
  if (!AudioContext || signal.aborted) return;

  const context = new AudioContext();
  const close = () => {
    if (context.state !== 'closed') void context.close().catch(() => {});
  };
  signal.addEventListener('abort', close, { once: true });
  try {
    const [sdk, session] = await Promise.all([
      import('microsoft-cognitiveservices-speech-sdk'),
      requestSpeechSession(organizationId, signal),
      context.resume()
    ]);
    signal.throwIfAborted();
    await playSpeech(sdk, createSynthesisConfig(sdk, session), context, text, { signal });
  } finally {
    signal.removeEventListener('abort', close);
    close();
  }
}

export async function connectWrenVoice({ organizationId, signal, onSpeechStart, onPartialTranscript, onTranscript, onError }) {
  const AudioContext = audioContextClass();
  const context = new AudioContext();
  let microphone;
  let recognizer;
  let renewal;
  let utteranceStarted = false;
  const close = () => {
    window.clearTimeout(renewal);
    microphone?.getTracks().forEach((track) => track.stop());
    const currentRecognizer = recognizer;
    recognizer = null;
    currentRecognizer?.close();
    if (context.state !== 'closed') void context.close().catch(() => {});
  };
  signal.addEventListener('abort', close, { once: true });

  try {
    const [sdk, session] = await Promise.all([
      import('microsoft-cognitiveservices-speech-sdk'),
      requestSpeechSession(organizationId, signal),
      context.resume()
    ]);
    signal.throwIfAborted();
    microphone = await navigator.mediaDevices.getUserMedia({
      audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true }
    });
    signal.throwIfAborted();

    sdk.SpeechRecognizer.enableTelemetry(false);
    const recognitionConfig = sdk.SpeechConfig.fromAuthorizationToken(session.token, session.region);
    recognitionConfig.speechRecognitionLanguage = 'en-US';
    recognitionConfig.setProperty(sdk.PropertyId.Speech_SegmentationSilenceTimeoutMs, '800');
    const input = sdk.AudioConfig.fromStreamInput(microphone);
    input.setProperty('MICROPHONE-WorkletSourceUrl', new URL(processorUrl, window.location.href).href);
    recognizer = new sdk.SpeechRecognizer(recognitionConfig, input);
    const synthesisConfig = createSynthesisConfig(sdk, session);

    let muted = false;
    let needsNewSpeech = false;
    const speechStarted = () => {
      if (muted || signal.aborted || utteranceStarted) return;
      needsNewSpeech = false;
      utteranceStarted = true;
      onSpeechStart();
    };
    recognizer.speechStartDetected = speechStarted;
    recognizer.recognizing = (_, event) => {
      if (muted || signal.aborted) return;
      const transcript = event.result.text ?? '';
      if (transcript) speechStarted();
      onPartialTranscript(transcript);
    };
    recognizer.recognized = (_, event) => {
      utteranceStarted = false;
      if (muted || signal.aborted) return;
      const matched = !needsNewSpeech && event.result.reason === sdk.ResultReason.RecognizedSpeech;
      onTranscript(matched ? event.result.text ?? '' : '');
    };
    const connectionLost = () => onError('Wren voice disconnected. Start voice again to reconnect.');
    recognizer.canceled = connectionLost;
    recognizer.sessionStopped = connectionLost;
    microphone.getAudioTracks().forEach((track) => track.addEventListener('ended', connectionLost, { once: true }));

    await new Promise((resolve, reject) => {
      const fail = () => {
        signal.removeEventListener('abort', fail);
        reject(new Error('Could not start speech recognition. Please try again.'));
      };
      signal.addEventListener('abort', fail, { once: true });
      recognizer.startContinuousRecognitionAsync(() => {
        signal.removeEventListener('abort', fail);
        resolve();
      }, fail);
    });
    signal.throwIfAborted();

    const renew = async () => {
      try {
        const { token } = await requestSpeechSession(organizationId, signal);
        if (signal.aborted) return;
        recognizer.authorizationToken = token;
        synthesisConfig.authorizationToken = token;
        renewal = window.setTimeout(renew, 8 * 60_000);
      } catch {
        if (!signal.aborted) connectionLost();
      }
    };
    renewal = window.setTimeout(renew, 8 * 60_000);

    return {
      setMuted: (value) => {
        muted = value;
        utteranceStarted = false;
        needsNewSpeech = true;
        microphone.getAudioTracks().forEach((track) => { track.enabled = !muted; });
      },
      speak: (text, options) => playSpeech(sdk, synthesisConfig, context, text, options)
    };
  } catch (error) {
    close();
    throw error;
  }
}
