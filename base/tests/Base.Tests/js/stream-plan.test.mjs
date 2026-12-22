// The decisions of the live streams without a page (run by LiveStreamClientTests in node): StreamPlan.mjs is a copy of Components/Script/stream-plan.js.
import test from 'node:test';
import assert from 'node:assert/strict';
import { backoffMs, reloadOnce, inDeskFrame, BACKOFF_MAX_MS } from './StreamPlan.mjs';

test('back-off after a refused stream: 5 s, 10 s, 20 s, 40 s, then 60 s, with at most a quarter of jitter', () => {
  assert.deepEqual([1, 2, 3, 4, 5, 9].map((n) => backoffMs(n, 0)), [5000, 10000, 20000, 40000, 60000, 60000]);
  assert.equal(backoffMs(1, 1), 6250);
  assert.ok(backoffMs(30, 1) <= BACKOFF_MAX_MS * 1.25);
  assert.equal(backoffMs(0, 0), 5000);
});

test('a Retry-After from the server is a floor, capped at the maximum', () => {
  assert.equal(backoffMs(1, 0, 30), 30000);
  assert.equal(backoffMs(1, 0, 999), 60000);
  assert.equal(backoffMs(3, 0, 5), 20000);
});

const memory = () => { const m = new Map(); return { getItem: (k) => m.get(k) ?? null, setItem: (k, v) => m.set(k, v) }; };

test('a job reloads the page once: a second reload for the same job is refused, another job is not', () => {
  const store = memory();
  assert.equal(reloadOnce(store, 'job-1', 1000), true);
  assert.equal(reloadOnce(store, 'job-1', 2000), false);
  assert.equal(reloadOnce(store, 'job-1', 30000), false);
  assert.equal(reloadOnce(store, 'job-2', 2000), true);
  assert.equal(reloadOnce(store, 'job-1', 62000), true);          // much later: a new run of the panel
});

test('a store that fails never reloads', () => {
  const broken = { getItem() { throw new Error('no'); }, setItem() { throw new Error('no'); } };
  assert.equal(reloadOnce(broken, 'job-1'), false);
});

test('a page in a frame of the same origin is a desk frame (no bell stream); the top page and a foreign parent are not', () => {
  const top = { location: { origin: 'https://app.example' } }; top.parent = top;
  const inner = { location: { origin: 'https://app.example' }, parent: top };
  const foreign = { location: { origin: 'https://app.example' }, get parent() { return { get location() { throw new Error('cross-origin'); } }; } };
  const other = { location: { origin: 'https://app.example' }, parent: { location: { origin: 'https://os.example' } } };
  assert.equal(inDeskFrame(inner), true);
  assert.equal(inDeskFrame(top), false);
  assert.equal(inDeskFrame(foreign), false);
  assert.equal(inDeskFrame(other), false);
});
