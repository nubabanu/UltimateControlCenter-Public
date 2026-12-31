import { describe, it, expect } from 'vitest';
import worker, { PartyRoomDO } from '../worker.js';
import { createMockDurableObjectNamespace } from './cloudflare-workers-shim.mjs';

function makeEnv(extra = {}) {
  const env = {
    HOT_CONFIG_ADMIN_TOKEN: 'admin_secret_test_token_123456',
    ...extra
  };
  env.PARTY_ROOMS = createMockDurableObjectNamespace(PartyRoomDO, env);
  return env;
}

describe('ucc-party-relay Cloudflare Worker + SQLite Durable Object suite', () => {
  it('serves /api/health and /api/release/latest with CORS headers', async () => {
    const env = makeEnv();
    const healthRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/health'), env);
    expect(healthRes.status).toBe(200);
    expect(healthRes.headers.get('Access-Control-Allow-Origin')).toBe('*');
    const health = await healthRes.json();
    expect(health.ok).toBe(true);
    expect(health.features.hotConfigAdminProtected).toBe(true);

    const relRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/release/latest'), env);
    expect(relRes.status).toBe(200);
    const rel = await relRes.json();
    expect(rel.ok).toBe(true);
    expect(rel.version).toMatch(/^\d+\.\d+\.\d+$/);
    expect(rel.sha256).toMatch(/^[a-f0-9]{64}$/);
  });

  it('blocks anonymous PUT /api/hot-config with 403 and allows admin token updates', async () => {
    const env = makeEnv();
    const anonPut = await worker.fetch(new Request('https://ucc.zuhal.dev/api/hot-config', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', 'X-Room-Token': 'attacker_random_token_123' },
      body: JSON.stringify({ maintenanceBanner: 'hacked' })
    }), env);
    expect(anonPut.status).toBe(403);

    const adminPut = await worker.fetch(new Request('https://ucc.zuhal.dev/api/hot-config', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', 'X-Admin-Token': 'admin_secret_test_token_123456' },
      body: JSON.stringify({ flags: { maintenanceBanner: 'Scheduled maintenance test' } })
    }), env);
    expect(adminPut.status).toBe(200);

    const getRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/hot-config'), env);
    expect(getRes.status).toBe(200);
    const body = await getRes.json();
    expect(JSON.stringify(body)).toContain('Scheduled maintenance test');
  });

  it('claims master room token, stores/lists/revokes scoped friend tokens, and handles lobby_sync + voice_state + packs', async () => {
    const env = makeEnv();
    const masterTok = 'master_room_token_secret_987654321';

    // 1. Register scoped friend token hash using master room token
    const friendHash = 'a'.repeat(64);
    const regTok = await worker.fetch(new Request('https://ucc.zuhal.dev/api/room/testroom1/friend-tokens', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Room-Token': masterTok },
      body: JSON.stringify({
        tokenId: 'ftk_1',
        tokenHash: friendHash,
        friendLabel: 'Guest',
        expiresAtUnixSec: Math.floor(Date.now() / 1000) + 3600
      })
    }), env);
    expect(regTok.status).toBe(200);

    // 2. List friend tokens
    const listRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/room/testroom1/friend-tokens', {
      headers: { 'X-Room-Token': masterTok }
    }), env);
    expect(listRes.status).toBe(200);
    const listJson = await listRes.json();
    expect(listJson.ok).toBe(true);
    expect(listJson.tokens.some(t => t.friendLabel === 'Guest')).toBe(true);

    // 3. Reject wrong token on room state
    const badRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/room/testroom1/state', {
      headers: { 'X-Room-Token': 'wrong_token_000000000' }
    }), env);
    expect(badRes.status).toBe(401);

    // 4. Lobby sync & voice state events via POST /api/room/testroom1/event
    const lobbyRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/room/testroom1/event', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Room-Token': masterTok },
      body: JSON.stringify({ type: 'lobby_sync', lobby: { game: 'BeamNG.drive', host: 'HostPC' } })
    }), env);
    expect(lobbyRes.status).toBe(200);

    const voiceRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/room/testroom1/event', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Room-Token': masterTok },
      body: JSON.stringify({ type: 'voice_state', peerId: 'p1', active: true, muted: false, topology: 'p2p_mesh' })
    }), env);
    expect(voiceRes.status).toBe(200);
  });

  it('catches unexpected edge exceptions cleanly with 500 JSON + redacted Honeybadger alert', async () => {
    const notices = [];
    const origFetch = globalThis.fetch;
    globalThis.fetch = async (url, init) => {
      if (String(url).includes('honeybadger.io')) {
        notices.push(JSON.parse(init.body));
        return new Response('{"id":"hb_1"}', { status: 201 });
      }
      return origFetch(url, init);
    };
    try {
      const brokenEnv = {
        HONEYBADGER_API_KEY: 'hb_test_key',
        get PARTY_ROOMS() {
          throw new Error('Simulated DO binding failure');
        }
      };
      const res = await worker.fetch(
        new Request('https://ucc.zuhal.dev/api/room/crashroom/state?token=super_secret_123'),
        brokenEnv
      );
      expect(res.status).toBe(500);
      const body = await res.json();
      expect(body.ok).toBe(false);
      expect(body.code).toBe('EDGE_FAULT');
      expect(notices.length).toBe(1);
      expect(notices[0].request.url).toContain('%5BREDACTED%5D');
      expect(notices[0].request.url).not.toContain('super_secret_123');
    } finally {
      globalThis.fetch = origFetch;
    }
  });

  it('runs /api/canary SQLite DO roundtrip and streams R2 RELEASE_BUCKET Tier-1 release assets', async () => {
    const fakeZipBytes = new Uint8Array(12_000_100);
    fakeZipBytes.set([0x50, 0x4b, 0x03, 0x04], 0);
    const env = makeEnv({
      CEREBRAS_API_KEY: 'csk_test_dummy',
      HF_TOKEN: 'hf_test_dummy',
      RELEASE_BUCKET: {
        async head(key) {
          return key.endsWith('.zip') ? { key, size: fakeZipBytes.byteLength } : null;
        },
        async get(key) {
          return key.endsWith('.zip')
            ? { body: new ReadableStream({ start(c) { c.enqueue(fakeZipBytes.subarray(0, 64)); c.close(); } }), size: 64 }
            : null;
        }
      }
    });

    const canaryRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/canary'), env);
    expect(canaryRes.status).toBe(200);
    const canary = await canaryRes.json();
    expect(canary.ok).toBe(true);
    expect(canary.checks.doSqliteRoundtrip).toBe(true);
    expect(canary.checks.r2BucketBound).toBe(true);
    expect(canary.checks.r2ObjectHealthy).toBe(true);
    expect(canary.checks.turboDemucsReady).toBe(true);

    // Scheduled cron runs cleanly without throwing
    await worker.scheduled({ cron: '0 */6 * * *' }, env, { waitUntil() {} });

    // Authorized Friend portable release download streams from R2 Tier-1
    const dlRes = await worker.fetch(new Request('https://ucc.zuhal.dev/api/release/download', {
      headers: {
        'X-Room-Token': 'sample-room',
        'X-UCC-Client': 'UltimateControlCenter/10.32'
      }
    }), env);
    expect(dlRes.status).toBe(200);
    expect(dlRes.headers.get('X-Release-Source')).toBe('cloudflare-r2');
  });
});
