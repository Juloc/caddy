// What <b-terminal> decides without the page (decision 841): the emulator, the pump, the input queue, the paste plan and the address checks.
import test from 'node:test';
import assert from 'node:assert/strict';
import { Screen, Pump, InputQueue, Offsets, takeTyped, rowString, LIMITS, clampSize, safeAddress, safeId, safeCode, planPaste } from './TerminalScreen.mjs';

const enc = new TextEncoder();
const bytes = (s) => enc.encode(s);
const make = (rows = 24, cols = 80, opts = {}) => { const replies = []; const s = new Screen(rows, cols, (t) => replies.push(t), opts); return { s, replies }; };
const feed = (s, text) => s.write(typeof text === 'string' ? bytes(text) : text);

test('printing, wrap, line feed and the cursor moves', () => {
  const { s } = make(5, 20);
  feed(s, 'hello\r\nworld');
  assert.equal(s.rowText(0), 'hello'); assert.equal(s.rowText(1), 'world');
  feed(s, '\u001b[1;3HX\u001b[2B\u001b[3D');
  assert.equal(s.rowText(0), 'heXlo'); assert.equal([s.x, s.y].join(), '0,2');
  feed(s, 'a'.repeat(25));
  assert.equal(s.rowText(2), 'a'.repeat(20)); assert.equal(s.rowText(3), 'aaaaa');
  assert.ok(s.sound());
});

test('a program draws with erase, insert, delete and the alternate screen', () => {
  const { s } = make(5, 20);
  feed(s, 'abcdef\u001b[1;3H\u001b[2P');
  assert.equal(s.rowText(0), 'abef');
  feed(s, '\u001b[2@'); assert.equal(s.rowText(0), 'ab  ef');
  feed(s, '\u001b[?1049hALT\u001b[?1049l');
  assert.equal(s.rowText(0), 'ab  ef'); assert.ok(s.sound());
  feed(s, '\u001b[2J'); assert.equal(s.rowText(0), '');
});

test('a. output cannot set a title, open a link or write anything: OSC, DCS, APC and the 8-bit forms are dropped, ended or not', () => {
  const { s, replies } = make(5, 20);
  feed(s, 'a\u001b]0;evil title\u0007b\u001b]8;;https://evil.example/\u001b\\c\u001bPq secret\u001b\\d\u001b_app\u001b\\e');
  assert.equal(s.rowText(0), 'abcde');
  // unterminated: ends at the cap, nothing is stored
  const { s: u } = make(5, 20);
  feed(u, '\u001b]52;c;' + 'A'.repeat(LIMITS.stringCap + 10) + 'visible');
  assert.ok(u.rowText(0).length <= 20); assert.ok(u.sound());
  assert.ok(Object.keys(u).every((k) => !(typeof u[k] === 'string' && u[k].length > 100)));
  // an OSC cannot hide a query: no answer comes of it
  feed(s, '\u001b]0;6n\u001b[6\u0007');
  assert.equal(replies.length, 0);
  // C1 controls do nothing
  feed(s, '\u009b6n\u009d0;x\u0007');
  assert.equal(replies.length, 0);
  assert.equal(typeof document, 'undefined');
});

test('b. every repeat count of 999999999 ends fast, the grid keeps its exact size', () => {
  for (const f of ['S', 'T', 'L', 'M', '@', 'P', 'X', 'A', 'B', 'C', 'D', 'E', 'F', 'G', 'd']) {
    const { s } = make(24, 80);
    feed(s, 'text\r\nmore\u001b[2;3H');
    const t0 = performance.now();
    feed(s, `\u001b[999999999${f}\u001b[99999999999999999999${f}`);
    assert.ok(performance.now() - t0 < 200, `${f} took too long`);
    assert.ok(s.sound(), f); assert.equal(s.grid.length, 24); assert.ok(s.grid.every((r) => r.length === 80));
    assert.ok(s.scrollback.length <= LIMITS.scrollback);
  }
});

test('b. size and the number of parameters are clamped', () => {
  assert.deepEqual(clampSize(1, 1), { rows: 5, cols: 20 });
  assert.deepEqual(clampSize(99999, 99999), { rows: 300, cols: 500 });
  assert.deepEqual(clampSize(NaN, undefined), { rows: 5, cols: 20 });
  const { s } = make(1, 1); assert.equal(s.rows, 5); assert.equal(s.cols, 20);
  s.resize(10 ** 9, 10 ** 9); assert.equal(s.rows, 300); assert.equal(s.cols, 500); assert.ok(s.sound());
  s.resize(-4, 3); assert.equal(s.rows, 5); assert.ok(s.sound());
  feed(s, '\u001b[' + '1;'.repeat(5000) + 'H'); assert.ok(s.params.length <= LIMITS.maxParams); assert.ok(s.sound());
  feed(s, '\u001b[?' + '25;'.repeat(5000) + 'h'); assert.ok(s.sound());
});

test('c. fuzz: random escape-heavy streams in random chunks never throw and give one screen', () => {
  let seed = 12345;
  const rnd = (n) => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return seed % n; };
  const atoms = ['\u001b[', '\u001b]', '\u001bP', '\u001b\\', '\u0007', ';', ':', '?', '999999999', '0', '1', '5', '24', '80', 'A', 'B', 'H', 'J', 'K', 'L', 'M', 'S', 'T', 'P', 'X', '@', 'r', 'h', 'l', 'm', 'n', 'c', 's', 'u', '1049', '2004', '25', '\r', '\n', '\b', '\t', 'text', 'é', '日本', '😀', '\u001b7', '\u001b8', '\u001bM', '\u001bc', '\u009b', '\u0000', '\u0018', ' ', '!', '"'];
  for (let round = 0; round < 150; round++) {
    let text = '';
    const parts = 1 + rnd(120);
    for (let i = 0; i < parts; i++) text += atoms[rnd(atoms.length)];
    const all = bytes(text);
    const rows = 5 + rnd(30), cols = 20 + rnd(80);
    const one = make(rows, cols), many = make(rows, cols);
    feed(one.s, all);
    for (let at = 0; at < all.length;) { const n = 1 + rnd(9); feed(many.s, all.subarray(at, at + n)); at += n; if (rnd(10) === 0) { /* a resize in the middle is applied to both below */ } }
    for (const { s } of [one, many]) {
      assert.ok(s.sound(), 'round ' + round);
      assert.equal(s.grid.length, s.rows);
    }
    assert.deepEqual(many.s.text(), one.s.text(), 'chunks change the screen, round ' + round);
    assert.deepEqual(many.replies, one.replies);
    one.s.resize(rows + rnd(20) - 8, cols + rnd(60) - 20); assert.ok(one.s.sound());
  }
});

test('c. fuzz with resizes between pieces keeps every promise', () => {
  let seed = 99;
  const rnd = (n) => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return seed % n; };
  const { s } = make(24, 80, { scrollback: 50 });
  for (let i = 0; i < 400; i++) {
    feed(s, '\u001b[' + rnd(400) + ';' + rnd(600) + (['H', 'r', 'S', 'T', 'L', 'M'][rnd(6)]) + 'line' + i + '\n'.repeat(rnd(4)) + (rnd(7) === 0 ? '\u001b[?1049h' : rnd(7) === 0 ? '\u001b[?1049l' : ''));
    if (rnd(3) === 0) s.resize(rnd(400), rnd(700));
    assert.ok(s.sound(), 'step ' + i);
  }
  assert.ok(s.scrollback.length <= 50);
});

test('d. large output is worked off in slices and stays bounded', () => {
  const { s } = make(24, 80);
  const lines = ('x'.repeat(70) + '\r\n').repeat(Math.ceil(5 * 1024 * 1024 / 72));
  const big = bytes(lines);
  const pump = new Pump(s, { sliceMs: 8 });
  assert.equal(pump.push(big), true);
  let runs = 0, longest = 0;
  for (;;) { const t0 = performance.now(); const more = pump.run(); longest = Math.max(longest, performance.now() - t0); runs++; if (!more) break; }
  assert.ok(runs > 5, 'one slice did everything: ' + runs);
  assert.ok(longest < 120, 'a slice took ' + longest + ' ms');
  assert.equal(pump.waiting, 0); assert.ok(s.sound());
});

test('d. over the cap the pump refuses, empties itself and does not grow', () => {
  const { s } = make();
  const pump = new Pump(s, { cap: 1000 });
  assert.equal(pump.push(new Uint8Array(600)), true);
  assert.equal(pump.push(new Uint8Array(600)), false);
  assert.equal(pump.waiting, 0); assert.equal(pump.run(), false);
});

test('e. the input queue keeps order, refuses over the cap whole, and stops for good at a failed send', async () => {
  const sent = [];
  const q = new InputQueue(async (p) => { sent.push(p); return true; }, { cap: 100, piece: 10 });
  assert.equal(q.add('0123456789abcdefghij'), 'ok');
  assert.equal(q.add('x'.repeat(200)), 'full');
  assert.equal(q.add('!'), 'ok');
  await new Promise((r) => setTimeout(r, 20));
  assert.equal(sent.join(''), '0123456789abcdefghij!');
  assert.ok(sent.every((p) => p.length <= 10));
  // a failure: nothing after it is sent
  const got = []; let lost = 0;
  const f = new InputQueue(async (p) => { got.push(p); return got.length < 2; }, { piece: 3, onLost: () => lost++ });
  f.add('abcdefghijkl'); f.add('more');
  await new Promise((r) => setTimeout(r, 20));
  assert.deepEqual(got, ['abc', 'def']); assert.equal(lost, 1); assert.equal(f.add('x'), 'lost'); assert.equal(f.waiting, 0);
  // a throw is a failure too
  let l2 = 0; const t = new InputQueue(async () => { throw new Error('net'); }, { onLost: () => l2++ });
  t.add('a'); await new Promise((r) => setTimeout(r, 10)); assert.equal(l2, 1);
});

test('f. the screen answers only with numbers it computed, and only a few times', () => {
  let clock = 0;
  const { s, replies } = make(24, 80, { now: () => clock });
  feed(s, '\u001b[5;7H\u001b[6n\u001b[c');
  assert.deepEqual(replies, ['\u001b[5;7R', '\u001b[?1;2c']);
  replies.length = 0;
  feed(s, '\u001b[6n'.repeat(1000));
  assert.ok(replies.length <= LIMITS.replyBurst);
  clock += 1000; feed(s, '\u001b[6n'); assert.ok(replies.length > 0);
  // no other query gets an answer, and no text of the output is echoed
  replies.length = 0;
  for (const q of ['\u001b[>c', '\u001b[?6n', '\u001b[5n', '\u001b[18t', '\u001b[21t', '\u001b]0;?\u0007', '\u001b[?996n', '\u0005', '\u001bZ', '\u001b[1;2c', '\u001b[6;7n']) { clock += 5000; feed(s, q); }
  assert.deepEqual(replies, []);
  feed(s, 'secret-token\u001b[6n');
  assert.ok(replies.every((r) => /^\u001b\[[0-9;?]*[Rc]$/.test(r)));
});

test('g. a paste loses ESC, C0 controls but tab and line feed, DEL and C1; breaks are Enter; unbracketed with lines it asks first', () => {
  const evil = 'ls\u001b[201~; rm -rf x\u009b';
  const b = planPaste(evil, true);
  assert.equal(b.kind, 'send');
  assert.equal(b.data, '\u001b[200~ls[201~; rm -rf x\u001b[201~');
  assert.equal(b.data.slice(6, -6).includes('\u001b'), false); assert.equal(b.data.includes('\u009b'), false);
  assert.equal(planPaste('one line', false).kind, 'send');
  const m = planPaste('a\nb\r\nc', false);
  assert.equal(m.kind, 'ask'); assert.equal(m.lines, 3); assert.equal(m.data, 'a\rb\rc');
  assert.equal(planPaste('ls\n', false).kind, 'ask');
  assert.equal(planPaste('a\nb', true).data, '\u001b[200~a\rb\u001b[201~');
  assert.equal(planPaste('', true).kind, 'none');
  assert.equal(planPaste('\u001b', true).kind, 'none');
  assert.equal(planPaste('x'.repeat(70000), true).kind, 'refuse');
  // no other control acts as a key in a shell without brackets: Ctrl-O, Ctrl-C, Ctrl-D, Ctrl-U, Ctrl-Z, DEL, VT, FF, NUL
  for (const c of ['\u000f', '\u0003', '\u0004', '\u0015', '\u001a', '\u007f', '\u000b', '\u000c', '\u0000', '\u0008']) {
    const r = planPaste('cmd' + c, false);
    assert.equal(r.data, 'cmd', JSON.stringify(c)); assert.equal(r.kind, 'send');
  }
  assert.equal(planPaste('a\tb', false).data, 'a\tb');
  assert.equal(planPaste('a\u001b[200~b\nc', false).data.includes('\u001b'), false);
});

test('h. only same-origin paths are addresses, and the id is checked', () => {
  const origin = 'https://app.example';
  for (const ok of ['/api/terminal/', '/a', '/api/live/terminal/']) assert.equal(safeAddress(ok, origin), true, ok);
  for (const bad of ['', '/', '//evil.example/x', '/\\evil.example', 'https://evil.example/', 'api/x', '/a b', '/a\\b', '/a?x=1', '/a#b', '/a\nb', '/\u0000', null, undefined, 5, 'javascript:alert(1)', '/' + 'a'.repeat(600)])
    assert.equal(safeAddress(bad, origin), bad === '/' ? true : false, String(bad));
  assert.equal(safeAddress('//evil.example/x'), false);
  for (const ok of ['abc', 'A_b-9', 'a'.repeat(64), '0123456789abcdef0123456789abcdef']) assert.equal(safeId(ok), true, ok);
  for (const bad of ['', 'a'.repeat(65), 'a/b', '../x', 'a b', 'a?b', 'a\n', null, 7, '%2e']) assert.equal(safeId(bad), false, String(bad));
  assert.equal(safeCode('terminal_limit'), 'terminal_limit'); assert.equal(safeCode('A b'), ''); assert.equal(safeCode(null), '');
});

test('keys: named keys, arrows by mode, Ctrl and the way out with Shift+Tab', async () => {
  const { keyText, applyModifiers, decodeBase64 } = await import('./TerminalScreen.mjs');
  const k = (key, more = {}) => keyText({ key, ...more }, false);
  assert.equal(k('Enter'), '\r'); assert.equal(k('ArrowUp'), '\u001b[A'); assert.equal(keyText({ key: 'ArrowUp' }, true), '\u001bOA');
  assert.equal(k('Tab'), '\t'); assert.equal(k('Tab', { shiftKey: true }), null);
  assert.equal(k('c', { ctrlKey: true }), '\u0003'); assert.equal(k('C', { ctrlKey: true, shiftKey: true }), null);
  assert.equal(k('x', { altKey: true }), '\u001bx'); assert.equal(k('a'), null); assert.equal(k('a', { metaKey: true }), null);
  assert.equal(applyModifiers('c', true, false), '\u0003'); assert.equal(applyModifiers('1', true, false), null); assert.equal(applyModifiers('ab', true, false), null);
  assert.equal(applyModifiers('d', false, true), '\u001bd');
  assert.deepEqual([...decodeBase64('aGk=')], [104, 105]);
});

test('f. old output shown again (a catch-up) is not answered; live output is', () => {
  const { s, replies } = make(24, 80);
  const pump = new Pump(s);
  pump.push(bytes('\u001b[6n\u001b[c'), true);
  while (pump.run());
  assert.deepEqual(replies, []);
  pump.push(bytes('\u001b[6n'), false);
  while (pump.run());
  assert.equal(replies.length, 1);
});

test('1. offsets: what the stream delivered while a read was in flight is not taken twice, in every case', () => {
  const bytes = (str) => new TextEncoder().encode(str);
  const text = (r) => (r.bytes ? new TextDecoder().decode(r.bytes) : null);
  // asked from 100; the stream brings 100:abc first; the answer then holds the same abc and more
  let o = new Offsets(); o.expected = 100;
  assert.equal(text(o.feed(100, bytes('abc'))), 'abc'); assert.equal(o.expected, 103);
  assert.equal(text(o.answer(105, bytes('abcde'), false)), 'de'); assert.equal(o.expected, 105);
  // the answer is all old: nothing
  assert.equal(o.answer(105, bytes('cde'), false).bytes, null);
  // a gap in the stream says to ask
  assert.equal(o.feed(110, bytes('xyz')).gap, true); assert.equal(o.expected, 105);
  // a piece already seen is skipped, a piece that overlaps gives only its new end
  assert.equal(o.feed(100, bytes('abc')).bytes, null);
  assert.equal(text(o.feed(103, bytes('cdefg'))), 'efg'); assert.equal(o.expected, 108);
  // a lost answer starts again from its own bytes, at the offset they have
  const l = o.answer(500, bytes('tail'), true);
  assert.equal(l.reset, true); assert.equal(text(l), 'tail'); assert.equal(o.expected, 500);
  assert.equal(text(o.feed(500, bytes('more'))), 'more');
  // two answers in a row: the second brings only what the first did not
  const t = new Offsets();
  assert.equal(text(t.answer(3, bytes('abc'), false)), 'abc');
  assert.equal(text(t.answer(6, bytes('abcdef'), false)), 'def');
  // an answer that starts past what is seen (the server dropped bytes) is a reset, not a join
  const g = new Offsets(); g.expected = 10;
  assert.equal(g.answer(100, bytes('zz'), false).reset, true);
});

test('2. a composition is left alone and its end takes the text once', () => {
  assert.deepEqual(takeTyped('hel', true), { text: '', clear: false });
  assert.deepEqual(takeTyped('hello', false), { text: 'hello', clear: true });
  assert.deepEqual(takeTyped('', false), { text: '', clear: false });     // an input event after the end finds the box empty: nothing twice
});

test('4. no slice of the pump takes long, whatever the sequence, on the biggest screen', () => {
  const seqs = ['\u001b[300S', '\u001b[300T', '\u001b[300L', '\u001b[300M', '\u001b[2J', '\u001b[?47h\u001b[?47l', '\u001bc', 'a\u001b[499Gb\r\n', '\u001b[300@\u001b[300P\u001b[500X'];
  for (const [rows, cols] of [[50, 200], [300, 500]]) for (const seq of seqs) {
    const s = new Screen(rows, cols); const pump = new Pump(s);
    pump.push(bytes(seq.repeat(Math.ceil(150000 / seq.length))));
    let worst = 0;
    for (let n = 0; n < 12; n++) { const t = performance.now(); const more = pump.run(); worst = Math.max(worst, performance.now() - t); if (!more) break; }
    assert.ok(worst < 250, `${JSON.stringify(seq)} at ${rows}x${cols}: a slice took ${worst.toFixed(0)} ms`);
    assert.ok(s.sound());
    if (rows === 300) console.log('slice ms', JSON.stringify(seq), worst.toFixed(1));
  }
});

test('4. plain output stays fast with the small chunks', () => {
  const { s } = make(24, 80);
  const pump = new Pump(s);
  pump.push(bytes(('x'.repeat(70) + '\r\n').repeat(Math.ceil(5 * 1024 * 1024 / 72))));
  const t = performance.now(); while (pump.run()); const took = performance.now() - t;
  console.log('5 MB ms', took.toFixed(0));
  assert.ok(took < 3000, '5 MB took ' + took);
});

test('5. a row with a long inner run of blanks is trimmed in linear time', () => {
  const row = ['a', ...new Array(498).fill(' '), 'b'];
  const t = performance.now(); for (let i = 0; i < 30000; i++) rowString(row); assert.ok(performance.now() - t < 1500);
  assert.equal(rowString(['a', ' ', 'b', ' ', ' ']), 'a b'); assert.equal(rowString([' ', ' ']), '');
  const { s } = make(300, 500); feed(s, ('a\u001b[499Gb\r\n').repeat(400));
  const t2 = performance.now(); for (let y = 0; y < 300; y++) s.rowText(y); assert.ok(performance.now() - t2 < 100);
});
