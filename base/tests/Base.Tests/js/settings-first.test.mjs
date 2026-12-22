// The settings page on a wide screen goes to its first area (decision 830).
import test from 'node:test';
import assert from 'node:assert/strict';
import { settingsFirst } from './SettingsLayout.mjs';

test('a wide screen goes to the first area', () => {
  assert.equal(settingsFirst('/settings/general', true, '/settings'), '/settings/general');
});

test('a phone keeps the list', () => {
  assert.equal(settingsFirst('/settings/general', false, '/settings'), null);
});

test('nothing to go to, or an address that is no path of this server, stays', () => {
  for (const bad of [null, undefined, '', '//evil.example/x', 'https://evil.example/x', 'javascript:1', 'general', 'x'.repeat(3000)]) assert.equal(settingsFirst(bad, true, '/settings'), null);
});

test('it never goes to the page it is on', () => {
  assert.equal(settingsFirst('/settings', true, '/settings'), null);
  assert.equal(settingsFirst('/settings#top', true, '/settings'), null);
});
