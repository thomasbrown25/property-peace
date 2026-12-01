import assert from 'node:assert/strict';
import test from 'node:test';
import { getWrenChecklistCameraIntent } from './wrenChecklistCamera.js';

test('opens the camera only for an explicit photo request', () => {
  assert.equal(getWrenChecklistCameraIntent('Yes, take a photo.'), 'open');
  assert.equal(getWrenChecklistCameraIntent('Open the camera'), 'open');
  assert.equal(getWrenChecklistCameraIntent('How is the kitchen sink?'), null);
});

test('captures only after the live camera is already open', () => {
  assert.equal(getWrenChecklistCameraIntent('Take photo', { cameraOpen: true }), 'capture');
  assert.equal(getWrenChecklistCameraIntent('Capture it', { cameraOpen: true }), 'capture');
  assert.equal(getWrenChecklistCameraIntent('Take photo', { cameraOpen: false }), 'open');
});
