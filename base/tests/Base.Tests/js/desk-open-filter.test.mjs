// The filter of the desk's "open a window" messages (decision 501), run by DeskDockTests in node: DeskOpenFilter.mjs is a copy of Components/DeskFrame/DeskOpenFilter.js.
import test from 'node:test';
import assert from 'node:assert/strict';
import { placeAllowed, acceptOpen, cleanTitle, cleanUrl, MAX_TITLE } from './DeskOpenFilter.mjs';

const APP = 'https://remote.example';
const frame = {};                       // stands for the contentWindow of the app's iframe
const open = (data, over = {}) => ({ data: { t: 'base.desk.open', ...data }, origin: APP, source: frame, ...over });
const ok = (event, origin = APP, win = frame) => acceptOpen(event, win, origin);

test('a good message gives the address at the app origin and the clean title', () => {
  assert.deepEqual(ok(open({ url: '/sessions/7', title: 'Session 7' })), { kind: 'open', url: 'https://remote.example/sessions/7', title: 'Session 7' });
  assert.deepEqual(ok(open({ url: 'https://remote.example/a?b=1#c' })), { kind: 'open', url: 'https://remote.example/a?b=1#c', title: '' });
  assert.deepEqual(ok({ data: { t: 'base.desk.title', title: ' New ' }, origin: APP, source: frame }), { kind: 'title', title: 'New' });
});

test('a message from another window is dropped, also with the right origin', () => {
  assert.equal(ok(open({ url: '/x' }, { source: {} })), null);
  assert.equal(ok(open({ url: '/x' }, { source: null })), null);
  assert.equal(ok(open({ url: '/x' }), APP, null), null);
});

test('a message from another origin is dropped', () => {
  for (const origin of ['https://evil.example', 'http://remote.example', 'https://remote.example:8443', 'null', '', undefined])
    assert.equal(ok(open({ url: '/x' }, { origin })), null, String(origin));
  assert.equal(ok(open({ url: '/x' }), 'null'), null);
  assert.equal(ok(open({ url: '/x' }, { origin: '' }), ''), null);
});

test('an address of another origin, a scheme that is not http(s), a user or a space is refused', () => {
  for (const url of ['https://evil.example/', '//evil.example/x', 'http://remote.example/', 'https://remote.example.evil.example/', ['https:', '', 'a:b' + String.fromCharCode(64) + 'remote.example/'].join('/'), 'javascript:alert(1)',
    'JaVaScRiPt:alert(1)', 'data:text/html,<b>x</b>', 'blob:https://remote.example/1', 'file:///etc/passwd', '/a b', '/a\nb', '', 5, null, undefined, {}, ['/x']])
    assert.equal(ok(open({ url })), null, String(url));
  assert.equal(cleanUrl('/' + 'a'.repeat(2100), APP), null);
});

test('the title is plain text of at most 120 characters', () => {
  const long = ok(open({ url: '/x', title: 'é'.repeat(500) }));
  assert.equal(Array.from(long.title).length, MAX_TITLE);
  assert.equal(cleanTitle('a\u0000b\nc'), 'a b c');
  assert.equal(ok(open({ url: '/x', title: 7 })), null);
  assert.equal(ok({ data: { t: 'base.desk.title' }, origin: APP, source: frame }), null);
  assert.equal(cleanTitle('😀'.repeat(200)).length, MAX_TITLE * 2);        // not cut in the middle of a character
});

test('the shape is fixed: other types, arrays and odd prototypes are dropped', () => {
  for (const data of [null, 'x', 5, [], { t: 'base.dock', items: [] }, { t: 'base.desk.nope' }, Object.create({ t: 'base.desk.open', url: '/x' })])
    assert.equal(ok({ data, origin: APP, source: frame }), null);
});

test('a place is decoded and compared without case, by whole segments', () => {
  for (const bad of ['/%73ign-out', '/%61pi/x', '/Desk', '/desk/', '/API/x', '/sign-in', '/connect', '/connect/x', '/oidc/a', '/.well-known/x', '/a%2F%2Fb', '/a%5Cb', '/a%00b', '/%E0%A4%A', '//x'])
    assert.equal(placeAllowed(bad, '/desk'), false, bad);
  for (const good of ['/', '/hosts', '/connections', '/sign-in-help', '/apis'])
    assert.equal(placeAllowed(good, '/desk'), true, good);
});
