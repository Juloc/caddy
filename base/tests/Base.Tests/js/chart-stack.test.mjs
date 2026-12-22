// The restacking of a stacked area chart (decision 534), run by ChartStackTests in node: ChartStack.mjs is a copy of Components/Chart/ChartStack.js, cases.json holds paths the server wrote.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { stackPaths } from './ChartStack.mjs';

const cases = JSON.parse(readFileSync(new URL('./cases.json', import.meta.url), 'utf8'));

test('with every layer shown the script draws the very paths the server drew', () => {
  for (const c of cases) assert.deepEqual(stackPaths(c.values, c.top, () => true), c.paths);
});

test('a hidden layer is null and the rest is stacked from 0 as if the layer were not there', () => {
  for (const c of cases) {
    const hidden = stackPaths(c.values, c.top, (s) => s !== 1);
    assert.equal(hidden[1], null);
    const without = stackPaths([c.values[0], c.values[2]], c.top, () => true);
    assert.equal(hidden[0], c.paths[0]);                // the layer under the hidden one does not move
    assert.equal(hidden[2], without[1]);                // the one above sits where it would without the hidden one
    assert.notEqual(hidden[2], c.paths[2]);
  }
});

test('the bottom layer hidden: the next one sits on 0', () => {
  const c = cases[2];
  const hidden = stackPaths(c.values, c.top, (s) => s !== 0);
  assert.equal(hidden[1], stackPaths([c.values[1]], c.top, () => true)[0]);
});
