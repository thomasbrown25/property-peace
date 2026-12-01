const normalize = (value) => String(value || '')
  .trim()
  .toLowerCase()
  .replace(/[.!?]+$/g, '')
  .replace(/\s+/g, ' ');

const capturePhrases = new Set(['take photo', 'take a photo', 'capture', 'capture it', 'take it', 'snap it', 'snap photo']);
const openPhrases = new Set([
  'yes', 'yes please', 'sure', 'okay', 'ok', 'take photo', 'take a photo', 'take picture', 'take a picture',
  'open camera', 'open the camera', 'use camera', 'use the camera'
]);

export const getWrenChecklistCameraIntent = (transcript, { cameraOpen = false } = {}) => {
  const phrase = normalize(transcript);
  if (!phrase) return null;
  if (cameraOpen && capturePhrases.has(phrase)) return 'capture';
  return openPhrases.has(phrase) || /^yes,? (take (a )?(photo|picture)|open (the )?camera|use (the )?camera)$/.test(phrase)
    ? 'open'
    : null;
};
