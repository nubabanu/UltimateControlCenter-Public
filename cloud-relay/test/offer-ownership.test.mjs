import { it, expect } from 'vitest';
import worker, { PartyRoomDO } from '../worker.js';
import { createMockDurableObjectNamespace } from './cloudflare-workers-shim.mjs';

it('retracts only the exact hosted room offer, even for the same title', async () => {
  const env = {};
  env.PARTY_ROOMS = createMockDurableObjectNamespace(PartyRoomDO, env);
  const post = (offerId, active, peerId='host', infoHash='a'.repeat(40)) =>
    worker.fetch(new Request('https://ucc.zuhal.dev/api/room/testoffer/swarm', {
      method:'POST',
      headers:{'Content-Type':'application/json','X-Room-Token':'test_room_987654321_only'},
      body:JSON.stringify({infoHash,peerId,endpoints:[],torrentMeta:{active,offerId,infoHash}})
    }),env);
  const first=await post('first',true);
  expect(first.status,await first.text()).toBe(200);
  expect((await post('second',true)).status).toBe(200);
  expect((await post('first',false)).status).toBe(409);
  expect((await post('second',false,'guest')).status).toBe(409);
  expect((await post('second',false,'host','f'.repeat(40))).status).toBe(409);
  const stopped=await post('second',false);
  expect(stopped.status).toBe(200);
  expect((await stopped.json()).torrentState.active).toBe(false);
  expect((await post('second',false)).status).toBe(409);
});
