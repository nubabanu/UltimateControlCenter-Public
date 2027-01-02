import test from 'node:test';
import assert from 'node:assert/strict';
import { useOverlayStatus } from '../src/composables/useOverlayStatus.js';

const status = (mode, corner = 'bottom-right') => ({ ok: true, config: { mode, corner } });

test('a resolved poll cannot replace the settings a queued edit is about to save', async () => {
  const poll = Promise.withResolvers();
  const hud = useOverlayStatus(() => poll.promise);
  hud.syncOverlayStatus(status('Full'));
  const read = hud.loadOverlayStatus();
  poll.resolve(status('Compact', 'top-left'));
  const save = hud.queueOverlayWrite(() => ({ ...hud.ovStatus.value.config, mode: 'Minimal' }));
  assert.equal(hud.ovBusy.value, true);
  assert.deepEqual(await save, { mode: 'Minimal', corner: 'bottom-right' });
  await read;
  assert.equal(hud.ovBusy.value, false);
});

test('a poll that returns after a save cannot undo the edit', async () => {
  const poll = Promise.withResolvers();
  const hud = useOverlayStatus(() => poll.promise);
  const read = hud.loadOverlayStatus();
  await hud.queueOverlayWrite(() => { hud.ovStatus.value = status('Minimal'); });
  poll.resolve(status('Compact'));
  await read;
  assert.equal(hud.ovStatus.value.config.mode, 'Minimal');
});

test('polling pauses through queued writes, including a failed first edit', async () => {
  let polls = 0;
  const hud = useOverlayStatus(() => { ++polls; return status('Full'); });
  const first = Promise.withResolvers();
  const second = Promise.withResolvers();
  const order = [];
  const save = hud.queueOverlayWrite(() => { order.push(1); return first.promise; });
  const retry = hud.queueOverlayWrite(() => { order.push(2); return second.promise; });
  await hud.loadOverlayStatus();
  assert.deepEqual(order, [1]);
  first.reject(new Error('Save failed'));
  await assert.rejects(save, /Save failed/);
  assert.deepEqual(order, [1, 2]);
  assert.equal(hud.ovBusy.value, true);
  await hud.loadOverlayStatus();
  assert.equal(polls, 0);
  second.resolve();
  await retry;
  assert.equal(hud.ovBusy.value, false);
  await hud.loadOverlayStatus();
  assert.equal(polls, 1);
  assert.equal(hud.ovStatus.value.config.mode, 'Full');
});

test('external HUD changes supersede pending status polls', async () => {
  const poll = Promise.withResolvers();
  const hud = useOverlayStatus(() => poll.promise);
  const read = hud.loadOverlayStatus();
  hud.syncOverlayStatus(status('Minimal'));
  poll.resolve(status('Full'));
  await read;
  assert.equal(hud.ovStatus.value.config.mode, 'Minimal');
});
