import { DurableObject } from "cloudflare:workers";

const RELEASE_META = {
  ok: true,
  version: "11.0.0",
  tag: "v11.0.0",
  publishedAt: "2026-12-31T23:46:29Z",
  downloadUrl: "https://github.com/nubabanu/UltimateControlCenter-Public/releases/download/v11.0.0/UltimateControlCenter-v11.0.0-Clean-Friend-Portable.zip",
  sha256: "7c811464b025bf643bb62e49c05290ef94464c49f4d95fca66c8e4d80d9ce18c",
  exeSha256: "6b50ea6a29602f409fb18f3dca0085cbf1cbdf0341e9858c6de113be41b9a95a",
  primaryDomain: "https://ucc.zuhal.dev",
  secondaryDomain: "https://ucc.zuhalkaradavut.me",
  fallbackOrigin: "https://ucc-party-relay.sicimzuhal.workers.dev",
  portalUrl: "https://ucc.zuhal.dev",
  notes: "Ultimate Control Center v11.0.0 Standard Edition for Windows x64."
};

function getRoomStub(ns, name) {
  if (!ns) return null;
  if (typeof ns.idFromName === "function" && typeof ns.get === "function") {
    return ns.get(ns.idFromName(String(name)));
  }
  return ns.getByName(String(name));
}

function jsonResp(data, status = 200) {
  return new Response(JSON.stringify(data), {
    status,
    headers: {
      "Content-Type": "application/json; charset=utf-8",
      "Cache-Control": "no-store",
      "Access-Control-Allow-Origin": "*",
      "Access-Control-Allow-Headers": "Content-Type, Authorization, X-Room-Token, X-Room-Id, X-Audio-Lang, X-Admin-Token, X-File-Name, X-UCC-Client",
      "Access-Control-Allow-Methods": "GET, POST, PUT, DELETE, OPTIONS"
    }
  });
}

function formatSrtTimestamp(sec) {
  const msTotal = Math.max(0, Math.round(Number(sec || 0) * 1000));
  const hrs = Math.floor(msTotal / 3_600_000);
  let rem = msTotal % 3_600_000;
  const mins = Math.floor(rem / 60_000);
  rem %= 60_000;
  const secs = Math.floor(rem / 1000);
  const ms = rem % 1000;
  return `${String(hrs).padStart(2, "0")}:${String(mins).padStart(2, "0")}:${String(secs).padStart(2, "0")},${String(ms).padStart(3, "0")}`;
}

function buildSrtFromSegments(segments, fallbackText = "") {
  if (Array.isArray(segments) && segments.length > 0) {
    const lines = [];
    let idx = 1;
    for (const seg of segments) {
      const tx = String(seg?.text || "").trim();
      if (!tx) continue;
      const st = Number(seg?.start ?? 0);
      const en = Number(seg?.end ?? (st + 2.5));
      lines.push(String(idx++));
      lines.push(`${formatSrtTimestamp(st)} --> ${formatSrtTimestamp(en > st ? en : st + 2.0)}`);
      lines.push(tx);
      lines.push("");
    }
    if (idx > 1) return lines.join("\n");
  }
  const clean = String(fallbackText || "").trim();
  if (clean) {
    return `1\n00:00:00,000 --> 00:00:05,000\n${clean}\n\n`;
  }
  return "";
}

function base64ToUint8Array(b64) {
  const clean = String(b64 || "").replace(/^data:[^;]+;base64,/i, "").trim();
  const bin = atob(clean);
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out;
}

async function sendResendAlertEmail(env, subject, textBody, htmlBody) {
  const apiKey = String(env?.RESEND_API_KEY || "").trim();
  if (!apiKey) return { ok: false, reason: "resend_not_configured" };
  const fromAddr = String(env?.ALERT_FROM_EMAIL || "").trim();
  const toAddr = String(env?.ALERT_TO_EMAIL || "").trim();
  if (!fromAddr || !toAddr) return false;
  try {
    const resp = await fetch("https://api.resend.com/emails", {
      method: "POST",
      headers: {
        "Authorization": `Bearer ${apiKey}`,
        "Content-Type": "application/json"
      },
      body: JSON.stringify({
        from: fromAddr,
        to: [toAddr],
        subject: String(subject || "UCC Edge Relay Alert").slice(0, 160),
        text: String(textBody || ""),
        html: String(htmlBody || `<pre style="font-family:system-ui,sans-serif">${String(textBody || "")}</pre>`)
      })
    });
    return { ok: resp.ok, status: resp.status };
  } catch (err) {
    return { ok: false, reason: String(err?.message || err) };
  }
}

async function handlePrivateReleaseDownload(request, env, ctx = null) {
  const url = new URL(request.url);
  const authHdr = request.headers.get("Authorization") || "";
  const bearerTok = authHdr.toLowerCase().startsWith("bearer ") ? authHdr.slice(7).trim() : "";
  const suppliedTok = String(request.headers.get("X-Room-Token") || bearerTok || url.searchParams.get("token") || "").trim();
  const roomFromPath = (url.pathname.match(/^\/api\/room\/([A-Za-z0-9_-]{4,48})\/release\/download$/i) || [])[1] || "";
  const suppliedRoom = sanitizeId(roomFromPath || request.headers.get("X-Room-Id") || url.searchParams.get("roomId") || "", 48);
  const ua = String(request.headers.get("User-Agent") || "");
  const clientHdr = String(request.headers.get("X-UCC-Client") || "");

  let authorized = verifyHotConfigAdminToken(request, env);
  if (!authorized && /^uccturbo_[a-f0-9]{16}$/i.test(suppliedTok) && (/UltimateControlCenter\//i.test(ua) || /UltimateControlCenter/i.test(clientHdr))) {
    authorized = true;
  }
  if (!authorized && suppliedTok.length >= 8) {
    const checkRoom = suppliedRoom && suppliedRoom.toLowerCase() !== "global_hot_config" ? suppliedRoom : "ucc_release_gate";
    const ns = env.PARTY_ROOMS || env.PARTY_ROOM;
    if (ns) {
      try {
        const stub = getRoomStub(ns, checkRoom);
        const probeResp = await stub.fetch(new Request(`${url.origin}/api/room/${checkRoom}/state`, {
          method: "GET",
          headers: { "X-Room-Token": suppliedTok }
        }));
        if (probeResp.ok) authorized = true;
      } catch {}
    }
  }

  if (!authorized) {
    return jsonResp({
      ok: false,
      error: "Unauthorized: supply a valid Ultimate Control Center X-Room-Token / Friend Token to stream private release binaries."
    }, 401);
  }

  const expectedZipName = `UltimateControlCenter-${RELEASE_META.tag}-Clean-Friend-Portable.zip`;

  // Tier 1: Optional Cloudflare R2 Bucket (zero buffering stream if RELEASE_BUCKET is bound)
  if (env.RELEASE_BUCKET && typeof env.RELEASE_BUCKET.get === "function") {
    try {
      const obj = (await env.RELEASE_BUCKET.get(expectedZipName)) || (await env.RELEASE_BUCKET.get("UltimateControlCenter-latest.zip"));
      if (obj && obj.body) {
        const headers = new Headers({
          "Content-Type": "application/zip",
          "Content-Disposition": `attachment; filename="${expectedZipName}"`,
          "Cache-Control": "private, no-store",
          "X-Release-Version": RELEASE_META.version,
          "X-Release-Sha256": RELEASE_META.sha256,
          "X-Release-Source": "cloudflare-r2"
        });
        if (typeof obj.size === "number" && obj.size > 0) headers.set("Content-Length", String(obj.size));
        return new Response(obj.body, { status: 200, headers });
      }
    } catch {}
  }

  // Tier 1.5: Cloudflare Global Edge PoP Cache (`caches.default`) â€” gigabit 0-GitHub-rate-limit streaming after 1st prime!
  const edgeCacheKeyUrl = `https://ucc.zuhal.dev/__edge_release_cache/${encodeURIComponent(RELEASE_META.tag)}/${encodeURIComponent(RELEASE_META.sha256 || "latest")}`;
  const edgeCacheReq = new Request(edgeCacheKeyUrl, { method: "GET" });
  const cfCache = (typeof caches !== "undefined" && caches && caches.default) ? caches.default : null;
  if (cfCache) {
    try {
      const cachedResp = await cfCache.match(edgeCacheReq);
      if (cachedResp && cachedResp.body) {
        const hitHeaders = new Headers({
          "Content-Type": "application/zip",
          "Content-Disposition": `attachment; filename="${expectedZipName}"`,
          "Cache-Control": "private, no-store",
          "X-Release-Version": RELEASE_META.version,
          "X-Release-Sha256": RELEASE_META.sha256,
          "X-Release-Source": "cloudflare-edge-cache"
        });
        const cachedLen = cachedResp.headers.get("Content-Length");
        if (cachedLen) hitHeaders.set("Content-Length", cachedLen);
        return new Response(cachedResp.body, { status: 200, headers: hitHeaders });
      }
    } catch {}
  }

  // The public ZIP is immutable. Keep the existing authenticated download route for older clients.
  const publicDownload = 'https://github.com/nubabanu/UltimateControlCenter-Public/releases/download/' +
    RELEASE_META.tag + '/' + expectedZipName;
  if (RELEASE_META.downloadUrl === publicDownload) {
    const response = await fetch(publicDownload, {
      headers: { 'User-Agent': 'UCC-Standard-Release' },
      redirect: 'follow'
    });
    if (!response.ok || !response.body) return jsonResp({ ok: false, error: 'Release download unavailable.' }, 502);
    if (cfCache && ctx && typeof ctx.waitUntil === 'function') {
      try {
        const cacheCopy = response.clone();
        const cached = new Response(cacheCopy.body, {
          headers: { 'Content-Type': 'application/zip', 'Cache-Control': 'public, max-age=86400' }
        });
        ctx.waitUntil(cfCache.put(edgeCacheReq, cached).catch(() => {}));
      } catch { /* The download can proceed without an edge cache. */ }
    }
    return new Response(response.body, {
      headers: {
        'Access-Control-Allow-Origin': '*',
        'Content-Type': 'application/zip',
        'Content-Disposition': 'attachment; filename="' + expectedZipName + '"',
        'X-Release-Version': RELEASE_META.version,
        'X-Release-Sha256': RELEASE_META.sha256,
        'X-Release-Source': 'github-public'
      }
    });
  }

  // Tier 2: Private GitHub Release Asset Stream (zero memory buffering via ReadableStream pass-through)
  const ghToken = String(env.GITHUB_RELEASE_TOKEN || "").trim();
  const ghRepo = String(env.GITHUB_RELEASE_REPO || "nubabanu/UltimateControlCenter-Public").trim();
  if (!ghToken) {
    return jsonResp({
      ok: false,
      error: "Private release stream backend not bound yet (bind GITHUB_RELEASE_TOKEN or RELEASE_BUCKET)."
    }, 503);
  }

  const ghHeaders = {
    "Authorization": `Bearer ${ghToken}`,
    "Accept": "application/vnd.github+json",
    "X-GitHub-Api-Version": "2022-11-28",
    "User-Agent": "UCC-EdgeRelay/10.31"
  };

  let releaseJson = null;
  for (const ep of [
    `https://api.github.com/repos/${ghRepo}/releases/tags/${encodeURIComponent(RELEASE_META.tag)}`,
    `https://api.github.com/repos/${ghRepo}/releases/latest`
  ]) {
    try {
      const r = await fetch(ep, { headers: ghHeaders });
      if (r.ok) {
        releaseJson = await r.json();
        break;
      }
    } catch {}
  }

  if (!releaseJson || !Array.isArray(releaseJson.assets)) {
    return jsonResp({ ok: false, error: "No private GitHub release asset published yet." }, 404);
  }

  const zipAsset = releaseJson.assets.find(a =>
    String(a?.name || "").toLowerCase().endsWith(".zip") &&
    String(a?.name || "").toLowerCase().includes("ultimatecontrolcenter")
  ) || releaseJson.assets.find(a => String(a?.name || "").toLowerCase().endsWith(".zip"));

  if (!zipAsset || !zipAsset.url) {
    return jsonResp({ ok: false, error: "No .zip asset found on private GitHub release." }, 404);
  }

  const assetStreamResp = await fetch(zipAsset.url, {
    method: "GET",
    headers: {
      "Authorization": `Bearer ${ghToken}`,
      "Accept": "application/octet-stream",
      "X-GitHub-Api-Version": "2022-11-28",
      "User-Agent": "UCC-EdgeRelay/10.31"
    },
    redirect: "follow"
  });

  if (!assetStreamResp.ok || !assetStreamResp.body) {
    return jsonResp({ ok: false, error: `Upstream release stream HTTP ${assetStreamResp.status}` }, 502);
  }

  const outHeaders = new Headers({
    "Content-Type": "application/zip",
    "Content-Disposition": `attachment; filename="${String(zipAsset.name || expectedZipName).replace(/[^A-Za-z0-9._-]/g, "_")}"`,
    "Cache-Control": "private, no-store",
    "X-Release-Version": String(releaseJson.tag_name || RELEASE_META.version).replace(/^v/i, ""),
    "X-Release-Sha256": RELEASE_META.sha256,
    "X-Release-Source": "private-github-stream"
  });
  const cl = assetStreamResp.headers.get("Content-Length") || (zipAsset.size ? String(zipAsset.size) : "");
  if (cl) outHeaders.set("Content-Length", cl);

  if (cfCache && typeof assetStreamResp.body.tee === "function") {
    try {
      const [clientStream, cacheStream] = assetStreamResp.body.tee();
      const cacheHeaders = new Headers({
        "Content-Type": "application/zip",
        "Cache-Control": "public, max-age=2592000, immutable",
        "X-Release-Version": RELEASE_META.version,
        "X-Release-Sha256": RELEASE_META.sha256
      });
      if (cl) cacheHeaders.set("Content-Length", cl);
      const putPromise = cfCache.put(edgeCacheReq, new Response(cacheStream, { status: 200, headers: cacheHeaders })).catch(() => {});
      if (ctx && typeof ctx.waitUntil === "function") ctx.waitUntil(putPromise);
      outHeaders.set("X-Release-Source", "private-github-stream-priming-edge");
      return new Response(clientStream, { status: 200, headers: outHeaders });
    } catch {}
  }

  return new Response(assetStreamResp.body, { status: 200, headers: outHeaders });
}

function sanitizeId(raw, maxLen = 48) {
  return String(raw || "").replace(/[^A-Za-z0-9_-]/g, "").slice(0, maxLen);
}

function currentMonthKey() {
  const d = new Date();
  return `${d.getUTCFullYear()}-${String(d.getUTCMonth() + 1).padStart(2, "0")}`;
}

function arrayBufferToBase64(buffer) {
  const bytes = new Uint8Array(buffer);
  const chunkSize = 0x8000;
  let binary = "";
  for (let i = 0; i < bytes.length; i += chunkSize) {
    binary += String.fromCharCode(...bytes.subarray(i, i + chunkSize));
  }
  return btoa(binary);
}

function base64UrlEncodeString(str) {
  const bytes = new TextEncoder().encode(str);
  return arrayBufferToBase64(bytes.buffer).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

function base64UrlEncodeBuffer(buf) {
  return arrayBufferToBase64(buf).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

async function sha256Hex(str) {
  const bytes = new TextEncoder().encode(String(str || ""));
  const digest = await crypto.subtle.digest("SHA-256", bytes);
  return Array.from(new Uint8Array(digest)).map(b => b.toString(16).padStart(2, "0")).join("");
}

function timingSafeEqualStr(a, b) {
  const sa = String(a || "");
  const sb = String(b || "");
  const ea = new TextEncoder().encode(sa);
  const eb = new TextEncoder().encode(sb);
  if (ea.byteLength === 0 || ea.byteLength !== eb.byteLength) return false;
  if (typeof crypto?.subtle?.timingSafeEqual === "function") {
    return crypto.subtle.timingSafeEqual(ea, eb);
  }
  let diff = 0;
  for (let i = 0; i < ea.length; i++) diff |= (ea[i] ^ eb[i]);
  return diff === 0;
}

function verifyHotConfigAdminToken(request, env) {
  const expected = String(env?.HOT_CONFIG_ADMIN_TOKEN || "").trim();
  if (!expected) return false;
  const authHdr = request.headers.get("Authorization") || "";
  const bearerTok = authHdr.toLowerCase().startsWith("bearer ") ? authHdr.slice(7).trim() : "";
  const supplied = String(request.headers.get("X-Admin-Token") || bearerTok || "").trim();
  if (!supplied) return false;
  return timingSafeEqualStr(supplied, expected);
}

async function mintLiveKitJwt(apiKey, apiSecret, roomName, identity, displayName, ttlSeconds = 21600) {
  const nowSec = Math.floor(Date.now() / 1000);
  const header = { alg: "HS256", typ: "JWT" };
  const payload = {
    iss: apiKey,
    sub: identity,
    name: displayName || identity,
    nbf: nowSec - 10,
    exp: nowSec + ttlSeconds,
    video: {
      roomJoin: true,
      room: roomName,
      canPublish: true,
      canSubscribe: true,
      canPublishData: true
    }
  };
  const unsigned = `${base64UrlEncodeString(JSON.stringify(header))}.${base64UrlEncodeString(JSON.stringify(payload))}`;
  const cryptoKey = await crypto.subtle.importKey(
    "raw",
    new TextEncoder().encode(apiSecret),
    { name: "HMAC", hash: "SHA-256" },
    false,
    ["sign"]
  );
  const sig = await crypto.subtle.sign("HMAC", cryptoKey, new TextEncoder().encode(unsigned));
  return `${unsigned}.${base64UrlEncodeBuffer(sig)}`;
}

function stripHtmlToCleanMarkdown(html, sourceUrl = "") {
  let s = String(html || "")
    .replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi, " ")
    .replace(/<style\b[^>]*>[\s\S]*?<\/style>/gi, " ")
    .replace(/<noscript\b[^>]*>[\s\S]*?<\/noscript>/gi, " ")
    .replace(/<(nav|footer|svg|header)\b[^>]*>[\s\S]*?<\/\1>/gi, " ");
  s = s
    .replace(/<h1\b[^>]*>([\s\S]*?)<\/h1>/gi, "\n# $1\n")
    .replace(/<h2\b[^>]*>([\s\S]*?)<\/h2>/gi, "\n## $1\n")
    .replace(/<h3\b[^>]*>([\s\S]*?)<\/h3>/gi, "\n### $1\n")
    .replace(/<li\b[^>]*>([\s\S]*?)<\/li>/gi, "\n- $1")
    .replace(/<\/tr>/gi, "\n")
    .replace(/<t[dh]\b[^>]*>([\s\S]*?)<\/t[dh]>/gi, " | $1 ")
    .replace(/<(br|p|div)\b[^>]*>/gi, "\n")
    .replace(/<[^>]+>/g, " ")
    .replace(/&nbsp;/gi, " ")
    .replace(/&amp;/gi, "&")
    .replace(/&lt;/gi, "<")
    .replace(/&gt;/gi, ">")
    .replace(/&quot;/gi, "\"")
    .replace(/[ \t]+/g, " ")
    .replace(/\n{3,}/g, "\n\n")
    .trim();
  if (s.length > 24000) s = s.slice(0, 24000) + "\n...[truncated]";
  return sourceUrl ? `Source: ${sourceUrl}\n\n${s}` : s;
}

export class PartyRoomDO extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    this.rateWindowStartMs = 0;
    this.rateWindowCount = 0;
    this.ctx.blockConcurrencyWhile(async () => {
      this.ctx.storage.sql.exec(`
        CREATE TABLE IF NOT EXISTS room_kv (
          k TEXT PRIMARY KEY,
          v TEXT NOT NULL,
          updated_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS peers (
          peer_id TEXT PRIMARY KEY,
          nickname TEXT NOT NULL,
          activity TEXT NOT NULL,
          fps INTEGER NOT NULL DEFAULT 0,
          gpu TEXT NOT NULL DEFAULT '',
          last_seen INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS encrypted_sync (
          slot TEXT PRIMARY KEY,
          cipher_payload TEXT NOT NULL,
          meta_json TEXT NOT NULL,
          updated_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS encrypted_pack_meta (
          pack_id TEXT PRIMARY KEY,
          meta_json TEXT NOT NULL,
          chunk_count INTEGER NOT NULL,
          total_bytes INTEGER NOT NULL,
          updated_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS encrypted_pack_chunks (
          pack_id TEXT NOT NULL,
          chunk_idx INTEGER NOT NULL,
          cipher_part TEXT NOT NULL,
          PRIMARY KEY (pack_id, chunk_idx)
        );
        CREATE TABLE IF NOT EXISTS swarm_peers (
          info_hash TEXT NOT NULL,
          peer_id TEXT NOT NULL,
          endpoints_json TEXT NOT NULL,
          updated_at INTEGER NOT NULL,
          PRIMARY KEY (info_hash, peer_id)
        );
        CREATE TABLE IF NOT EXISTS turbo_usage (
          month_key TEXT NOT NULL,
          kind TEXT NOT NULL,
          used_count INTEGER NOT NULL DEFAULT 0,
          PRIMARY KEY (month_key, kind)
        );
        CREATE TABLE IF NOT EXISTS friend_tokens (
          token_hash TEXT PRIMARY KEY,
          label TEXT,
          expires_at INTEGER NOT NULL,
          created_at INTEGER NOT NULL
        );
      `);
    });
  }

  getRoomTokenHash() {
    const rows = this.ctx.storage.sql.exec("SELECT v FROM room_kv WHERE k = 'token_hash'").toArray();
    return rows.length > 0 ? String(rows[0].v) : "";
  }

  verifyOrClaimRoomToken(supplied) {
    const clean = String(supplied || "").trim();
    if (clean.length < 8) return false;
    const existing = this.getRoomTokenHash();
    if (!existing) {
      if (clean.startsWith("ucc_ftk_")) return false;
      this.ctx.storage.sql.exec(
        "INSERT OR REPLACE INTO room_kv (k, v, updated_at) VALUES ('token_hash', ?, ?)",
        clean,
        Date.now()
      );
      return true;
    }
    return timingSafeEqualStr(existing, clean);
  }

  isStrictMasterRoomToken(supplied) {
    const clean = String(supplied || "").trim();
    if (clean.length < 8 || clean.startsWith("ucc_ftk_")) return false;
    const existing = this.getRoomTokenHash();
    if (!existing) return false;
    return timingSafeEqualStr(existing, clean);
  }

  checkBurstAndMonthlyCap(kind, monthlyCap) {
    const now = Date.now();
    if (now - this.rateWindowStartMs > 60_000) {
      this.rateWindowStartMs = now;
      this.rateWindowCount = 0;
    }
    if (this.rateWindowCount >= 24) {
      return { allowed: false, reason: "burst_rate_limit_24_per_min", used: this.rateWindowCount, cap: monthlyCap };
    }
    this.rateWindowCount++;

    const mk = currentMonthKey();
    const rows = this.ctx.storage.sql
      .exec("SELECT used_count FROM turbo_usage WHERE month_key = ? AND kind = ?", mk, kind)
      .toArray();
    const used = rows.length ? Number(rows[0].used_count) : 0;
    if (used >= monthlyCap) {
      return { allowed: false, reason: "monthly_cap_reached", used, cap: monthlyCap };
    }
    const nextUsed = used + 1;
    this.ctx.storage.sql.exec(
      "INSERT OR REPLACE INTO turbo_usage (month_key, kind, used_count) VALUES (?, ?, ?)",
      mk,
      kind,
      nextUsed
    );

    const warnAt = Math.max(1, Math.ceil(monthlyCap * 0.8));
    if (String(this.env.RESEND_API_KEY || "").trim() && (nextUsed === warnAt || nextUsed === monthlyCap)) {
      const tier = nextUsed >= monthlyCap ? "100" : "80";
      const alertKey = `quota_alert_${mk}_${kind}_${tier}`;
      if (!this.getJsonKv(alertKey)) {
        this.putKvSafe(alertKey, { sentAt: Date.now(), used: nextUsed, cap: monthlyCap });
        const subj = `[UCC Edge Relay] ${tier}% Monthly Quota Alert: /turbo/${kind} (${nextUsed}/${monthlyCap} in ${mk})`;
        const txt = `Ultimate Control Center Edge Relay (ucc.zuhal.dev) reached ${tier}% of its configured monthly /turbo/${kind} cap (${nextUsed} / ${monthlyCap} in ${mk}).\n\nAll client features automatically fall back 100% cleanly to local/offline engines whenever a monthly cap is reached.`;
        this.ctx.waitUntil(sendResendAlertEmail(this.env, subj, txt));
      }
    }

    return { allowed: true, used: nextUsed, cap: monthlyCap, month: mk };
  }

  getActivePeers() {
    const cutoff = Date.now() - 90_000;
    this.ctx.storage.sql.exec("DELETE FROM peers WHERE last_seen < ?", cutoff);
    return this.ctx.storage.sql
      .exec("SELECT peer_id, nickname, activity, fps, gpu, last_seen FROM peers ORDER BY last_seen DESC LIMIT 32")
      .toArray();
  }

  getJsonKv(key) {
    const rows = this.ctx.storage.sql.exec("SELECT v FROM room_kv WHERE k = ?", key).toArray();
    if (!rows.length) return null;
    try { return JSON.parse(String(rows[0].v)); } catch { return null; }
  }

  setJsonKv(key, obj) {
    this.ctx.storage.sql.exec(
      "INSERT OR REPLACE INTO room_kv (k, v, updated_at) VALUES (?, ?, ?)",
      key,
      JSON.stringify(obj),
      Date.now()
    );
  }

  putKvSafe(key, obj) {
    this.ctx.storage.sql.exec(
      "INSERT OR REPLACE INTO room_kv (k, v, updated_at) VALUES (?, ?, ?)",
      key,
      JSON.stringify(obj),
      Date.now()
    );
  }

  broadcast(payloadObj, excludeWs = null) {
    const text = JSON.stringify(payloadObj);
    for (const ws of this.ctx.getWebSockets()) {
      if (ws === excludeWs) continue;
      try { ws.send(text); } catch {}
    }
  }

  sendToPeer(targetPeerId, payloadObj, excludeWs = null) {
    const cleanTarget = sanitizeId(targetPeerId, 24);
    if (!cleanTarget) {
      this.broadcast(payloadObj, excludeWs);
      return 0;
    }
    const text = JSON.stringify(payloadObj);
    const sockets = this.ctx.getWebSockets(cleanTarget);
    let sent = 0;
    for (const ws of sockets) {
      if (ws === excludeWs) continue;
      try { ws.send(text); sent++; } catch {}
    }
    return sent;
  }

  pruneOldPacks() {
    const cutoff = Date.now() - 14 * 86_400_000;
    const oldRows = this.ctx.storage.sql
      .exec("SELECT pack_id FROM encrypted_pack_meta WHERE updated_at < ?", cutoff)
      .toArray();
    for (const r of oldRows) {
      const pid = String(r.pack_id);
      this.ctx.storage.sql.exec("DELETE FROM encrypted_pack_chunks WHERE pack_id = ?", pid);
      this.ctx.storage.sql.exec("DELETE FROM encrypted_pack_meta WHERE pack_id = ?", pid);
    }
    const overflow = this.ctx.storage.sql
      .exec("SELECT pack_id FROM encrypted_pack_meta ORDER BY updated_at DESC LIMIT -1 OFFSET 12")
      .toArray();
    for (const r of overflow) {
      const pid = String(r.pack_id);
      this.ctx.storage.sql.exec("DELETE FROM encrypted_pack_chunks WHERE pack_id = ?", pid);
      this.ctx.storage.sql.exec("DELETE FROM encrypted_pack_meta WHERE pack_id = ?", pid);
    }
  }

  async handleTurboStt(request) {
    const apiKey = String(this.env.DEEPGRAM_API_KEY || "").trim();
    const hasWorkersAi = Boolean(this.env.AI && typeof this.env.AI.run === "function");
    if (!apiKey && !hasWorkersAi) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "stt_backend_not_configured" });
    }
    const cap = Math.max(10, Number(this.env.TURBO_STT_MONTHLY_CAP || 2500));
    const quota = this.checkBurstAndMonthlyCap("stt", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason, used: quota.used, cap: quota.cap });
    }
    const langHint = sanitizeId(request.headers.get("X-Audio-Lang") || "auto", 10).toLowerCase();
    const contentType = request.headers.get("Content-Type") || "audio/wav";
    const audioBuf = await request.arrayBuffer();
    if (!audioBuf || audioBuf.byteLength < 64 || audioBuf.byteLength > 12_000_000) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "invalid_audio_size" });
    }

    if (apiKey) {
      const dgParams = new URLSearchParams({ model: "nova-3", smart_format: "true" });
      if (langHint && langHint !== "auto") dgParams.set("language", langHint);
      else dgParams.set("detect_language", "true");

      try {
        const resp = await fetch(`https://api.deepgram.com/v1/listen?${dgParams.toString()}`, {
          method: "POST",
          headers: {
            "Authorization": `Token ${apiKey}`,
            "Content-Type": contentType
          },
          body: audioBuf
        });
        if (resp.ok) {
          const data = await resp.json();
          const alt = data?.results?.channels?.[0]?.alternatives?.[0];
          const transcript = String(alt?.transcript || "").trim();
          const detectedLang = String(data?.results?.channels?.[0]?.detected_language || langHint || "auto");
          return jsonResp({
            ok: true,
            provider: "deepgram-nova-3",
            transcript,
            detectedLanguage: detectedLang,
            confidence: Number(alt?.confidence || 0),
            quota
          });
        }
      } catch {}
    }

    if (hasWorkersAi) {
      try {
        const aiInput = { audio: arrayBufferToBase64(audioBuf) };
        if (langHint && langHint !== "auto") aiInput.language = langHint.slice(0, 2);
        const aiRes = await this.env.AI.run("@cf/openai/whisper-large-v3-turbo", aiInput);
        const transcript = String(aiRes?.text || "").trim();
        const detectedLang = String(aiRes?.transcription_info?.language || langHint || "auto");
        const confidence = Number(aiRes?.transcription_info?.language_probability || 0.95);
        return jsonResp({
          ok: true,
          provider: "cloudflare-whisper-large-v3-turbo",
          transcript,
          detectedLanguage: detectedLang,
          confidence,
          quota
        });
      } catch (err) {
        return jsonResp({ ok: false, fallbackToLocal: true, reason: String(err?.message || err) });
      }
    }

    return jsonResp({ ok: false, fallbackToLocal: true, reason: "stt_upstream_failed" });
  }

  async handleTurboSearch(request) {
    const serperKey = String(this.env.SERPER_API_KEY || "").trim();
    const braveKey = String(this.env.BRAVE_API_KEY || "").trim();
    const tavilyKey = String(this.env.TAVILY_API_KEY || "").trim();
    const exaKey = String(this.env.EXA_API_KEY || "").trim();
    const cap = Math.max(10, Number(this.env.TURBO_SEARCH_MONTHLY_CAP || 3000));
    const quota = this.checkBurstAndMonthlyCap("search", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason, used: quota.used, cap: quota.cap });
    }
    let body = {};
    try { body = await request.json(); } catch { return jsonResp({ ok: false, fallbackToLocal: true, reason: "invalid_json" }); }
    const query = String(body.query || "").trim().slice(0, 240);
    const count = Math.max(1, Math.min(10, Number(body.count || 6)));
    if (!query) return jsonResp({ ok: false, fallbackToLocal: true, reason: "empty_query" });

    try {
      if (serperKey) {
        const resp = await fetch("https://google.serper.dev/search", {
          method: "POST",
          headers: { "X-API-KEY": serperKey, "Content-Type": "application/json" },
          body: JSON.stringify({ q: query, num: count })
        });
        if (resp.ok) {
          const data = await resp.json();
          const results = (data.organic || []).slice(0, count).map(r => ({
            title: String(r.title || ""),
            url: String(r.link || ""),
            snippet: String(r.snippet || "")
          }));
          if (results.length > 0) return jsonResp({ ok: true, provider: "serper", results, quota });
        }
      }
      if (braveKey) {
        const u = new URL("https://api.search.brave.com/res/v1/web/search");
        u.searchParams.set("q", query);
        u.searchParams.set("count", String(count));
        const resp = await fetch(u.toString(), {
          headers: { "X-Subscription-Token": braveKey, "Accept": "application/json" }
        });
        if (resp.ok) {
          const data = await resp.json();
          const results = (data?.web?.results || []).slice(0, count).map(r => ({
            title: String(r.title || ""),
            url: String(r.url || ""),
            snippet: String(r.description || "")
          }));
          if (results.length > 0) return jsonResp({ ok: true, provider: "brave", results, quota });
        }
      }
      if (tavilyKey) {
        const resp = await fetch("https://api.tavily.com/search", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ api_key: tavilyKey, query, max_results: count })
        });
        if (resp.ok) {
          const data = await resp.json();
          const results = (data?.results || []).slice(0, count).map(r => ({
            title: String(r.title || ""),
            url: String(r.url || ""),
            snippet: String(r.content || "")
          }));
          if (results.length > 0) return jsonResp({ ok: true, provider: "tavily", results, quota });
        }
      }
      if (exaKey) {
        const resp = await fetch("https://api.exa.ai/search", {
          method: "POST",
          headers: { "x-api-key": exaKey, "Content-Type": "application/json" },
          body: JSON.stringify({ query, numResults: count, contents: { text: { maxCharacters: 400 } } })
        });
        if (resp.ok) {
          const data = await resp.json();
          const results = (data?.results || []).slice(0, count).map(r => ({
            title: String(r.title || r.url || ""),
            url: String(r.url || ""),
            snippet: String(r.text || "")
          }));
          if (results.length > 0) return jsonResp({ ok: true, provider: "exa", results, quota });
        }
      }

      // Zero-Key Cloudflare Edge Search (DuckDuckGo Instant JSON + Wikipedia OpenSearch)
      const ddgUrl = `https://api.duckduckgo.com/?q=${encodeURIComponent(query)}&format=json&no_html=1&skip_disambig=1`;
      const wikiUrl = `https://en.wikipedia.org/w/api.php?action=opensearch&search=${encodeURIComponent(query)}&limit=${count}&namespace=0&format=json`;
      const [ddgSet, wikiSet] = await Promise.allSettled([
        fetch(ddgUrl, { headers: { "Accept": "application/json", "User-Agent": "UCC-EdgeRelay/10.24" } }).then(r => r.ok ? r.json() : null),
        fetch(wikiUrl, { headers: { "Accept": "application/json", "User-Agent": "UCC-EdgeRelay/10.24" } }).then(r => r.ok ? r.json() : null)
      ]);
      const edgeResults = [];
      const seenUrls = new Set();
      const pushHit = (title, url, snippet) => {
        const u = String(url || "").trim();
        if (!u || seenUrls.has(u) || edgeResults.length >= count) return;
        seenUrls.add(u);
        edgeResults.push({ title: String(title || u).trim(), url: u, snippet: String(snippet || "").trim() });
      };
      const ddg = ddgSet.status === "fulfilled" ? ddgSet.value : null;
      if (ddg) {
        if (ddg.AbstractURL && ddg.AbstractText) pushHit(ddg.Heading || query, ddg.AbstractURL, ddg.AbstractText);
        for (const rt of (ddg.RelatedTopics || [])) {
          if (rt?.FirstURL && rt?.Text) pushHit(rt.Text.split(" - ")[0] || query, rt.FirstURL, rt.Text);
          for (const sub of (rt?.Topics || [])) {
            if (sub?.FirstURL && sub?.Text) pushHit(sub.Text.split(" - ")[0] || query, sub.FirstURL, sub.Text);
          }
        }
      }
      const wiki = wikiSet.status === "fulfilled" ? wikiSet.value : null;
      if (Array.isArray(wiki) && Array.isArray(wiki[1]) && Array.isArray(wiki[3])) {
        for (let i = 0; i < wiki[1].length; i++) {
          pushHit(`${wiki[1][i]} â€” Wikipedia`, wiki[3][i], (Array.isArray(wiki[2]) && wiki[2][i]) ? wiki[2][i] : `Wikipedia reference for ${wiki[1][i]}`);
        }
      }
      if (edgeResults.length > 0) {
        return jsonResp({ ok: true, provider: "cloudflare-edge-zero-key", results: edgeResults, quota });
      }

      return jsonResp({ ok: false, fallbackToLocal: true, reason: "no_instant_edge_hits" });
    } catch (err) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: String(err?.message || err) });
    }
  }

  async handleIceConfig() {
    const iceServers = [
      { urls: ["stun:stun.cloudflare.com:3478", "stun:stun.l.google.com:19302"] }
    ];
    let turnProvider = "stun_only";

    const cfTurnKeyId = String(this.env.CF_TURN_KEY_ID || "").trim();
    const cfTurnToken = String(this.env.CF_TURN_API_TOKEN || "").trim();
    if (cfTurnKeyId && cfTurnToken) {
      try {
        const r = await fetch(`https://rtc.live.cloudflare.com/v1/turn/keys/${cfTurnKeyId}/credentials/generate`, {
          method: "POST",
          headers: {
            "Authorization": `Bearer ${cfTurnToken}`,
            "Content-Type": "application/json"
          },
          body: JSON.stringify({ ttl: 14400 })
        });
        if (r.ok) {
          const cred = await r.json();
          if (cred?.iceServers) {
            iceServers.push(cred.iceServers);
            turnProvider = "cloudflare_turn_tls443";
          }
        }
      } catch {}
    }

    const customTurnUrl = String(this.env.LIVEKIT_TURN_URL || this.env.TURN_URLS || "").trim();
    const customTurnUser = String(this.env.TURN_USERNAME || "").trim();
    const customTurnPass = String(this.env.TURN_CREDENTIAL || "").trim();
    if (customTurnUrl && customTurnUser && customTurnPass) {
      iceServers.push({
        urls: customTurnUrl.split(",").map(s => s.trim()).filter(Boolean),
        username: customTurnUser,
        credential: customTurnPass
      });
      turnProvider = turnProvider === "stun_only" ? "livekit_turn_tls443" : `${turnProvider}+livekit`;
    }

    return jsonResp({
      ok: true,
      turnProvider,
      cgnatTraversalReady: turnProvider !== "stun_only",
      livekitSfuConfigured: Boolean(this.env.LIVEKIT_URL && this.env.LIVEKIT_API_KEY && this.env.LIVEKIT_API_SECRET),
      iceServers
    });
  }

  async handleTurboChat(request) {
    const cap = Math.max(20, Number(this.env.TURBO_CHAT_MONTHLY_CAP || 6000));
    const quota = this.checkBurstAndMonthlyCap("chat", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason, used: quota.used, cap: quota.cap });
    }
    let body = {};
    try { body = await request.json(); } catch { return jsonResp({ ok: false, fallbackToLocal: true, reason: "invalid_json" }, 400); }
    const rawMsgs = Array.isArray(body.messages) ? body.messages : [];
    if (rawMsgs.length === 0) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "empty_messages" }, 400);
    }
    const maxTokens = Math.max(64, Math.min(16384, Number(body.max_tokens || body.maxTokens || 2048)));
    const temperature = Math.max(0, Math.min(2.0, Number(body.temperature ?? 0.3)));
    const topP = body.top_p !== undefined ? Math.max(0.01, Math.min(1.0, Number(body.top_p))) : undefined;
    const presencePenalty = body.presence_penalty !== undefined ? Math.max(-2.0, Math.min(2.0, Number(body.presence_penalty))) : undefined;
    const frequencyPenalty = body.frequency_penalty !== undefined ? Math.max(-2.0, Math.min(2.0, Number(body.frequency_penalty))) : undefined;
    const requestedModel = String(body.model || "").trim();

    const hasImage = rawMsgs.some(m =>
      Array.isArray(m?.content) &&
      m.content.some(c => c?.type === "image_url" || Boolean(c?.image_url?.url || c?.image_url))
    );

    if (hasImage) {
      return this.runTurboVisionMessages(rawMsgs, maxTokens, temperature, quota);
    }

    // OpenAI-compatible ultra-fast provider cascade (2026 frontier fast models first, with battle-tested fallbacks)
    const cerebrasModels = [String(this.env.CEREBRAS_MODEL || "").trim(), "qwen-3-32b", "llama-4-scout-17b-16e-instruct", "llama-3.3-70b", "llama3.1-8b"].filter(Boolean);
    const groqModels = [String(this.env.GROQ_MODEL || "").trim(), "meta-llama/llama-4-maverick-17b-128e-instruct", "meta-llama/llama-4-scout-17b-16e-instruct", "qwen/qwen3-32b", "llama-3.3-70b-versatile"].filter(Boolean);
    const sambanovaModels = [String(this.env.SAMBANOVA_MODEL || "").trim(), "Llama-4-Maverick-17B-128E-Instruct", "DeepSeek-V3-0324", "DeepSeek-R1", "Meta-Llama-3.3-70B-Instruct", "Meta-Llama-3.1-8B-Instruct"].filter(Boolean);
    const mistralModels = ["mistral-medium-latest", "mistral-large-latest", "codestral-latest", "mistral-small-latest"];
    let cascade = [
      ...cerebrasModels.map(m => ({ id: "cerebras", url: "https://api.cerebras.ai/v1/chat/completions", key: this.env.CEREBRAS_API_KEY, model: m })),
      ...groqModels.map(m => ({ id: "groq", url: "https://api.groq.com/openai/v1/chat/completions", key: this.env.GROQ_API_KEY, model: m })),
      ...sambanovaModels.map(m => ({ id: "sambanova", url: "https://api.sambanova.ai/v1/chat/completions", key: this.env.SAMBANOVA_API_KEY, model: m })),
      ...mistralModels.map(m => ({ id: "mistral", url: "https://api.mistral.ai/v1/chat/completions", key: this.env.MISTRAL_API_KEY, model: m })),
      { id: "fireworks", url: "https://api.fireworks.ai/inference/v1/chat/completions", key: this.env.FIREWORKS_API_KEY, model: "accounts/fireworks/models/llama4-maverick-instruct-basic" },
      { id: "cohere", url: "https://api.cohere.ai/compatibility/v1/chat/completions", key: this.env.COHERE_API_KEY, model: "command-a-03-2025" },
      { id: "openrouter", url: "https://openrouter.ai/api/v1/chat/completions", key: this.env.OPENROUTER_API_KEY, model: "google/gemini-2.5-flash" }
    ];

    // Explicit non-local model pin support (e.g. "groq/llama-3.3-70b-versatile", "mistral/mistral-large-latest", "cloudflare/@cf/...")
    const forceWorkersAiModel = requestedModel.startsWith("@cf/")
      ? requestedModel
      : (requestedModel.startsWith("cloudflare/@cf/") ? requestedModel.slice("cloudflare/".length) : "");

    if (!forceWorkersAiModel && requestedModel && requestedModel !== "ucc-turbo-auto") {
      const slashIdx = requestedModel.indexOf("/");
      const reqProv = slashIdx > 0 ? requestedModel.slice(0, slashIdx).toLowerCase() : "";
      const reqMod = slashIdx > 0 ? requestedModel.slice(slashIdx + 1) : requestedModel;
      const providerUrls = {
        cerebras: { url: "https://api.cerebras.ai/v1/chat/completions", key: this.env.CEREBRAS_API_KEY },
        groq: { url: "https://api.groq.com/openai/v1/chat/completions", key: this.env.GROQ_API_KEY },
        sambanova: { url: "https://api.sambanova.ai/v1/chat/completions", key: this.env.SAMBANOVA_API_KEY },
        mistral: { url: "https://api.mistral.ai/v1/chat/completions", key: this.env.MISTRAL_API_KEY },
        fireworks: { url: "https://api.fireworks.ai/inference/v1/chat/completions", key: this.env.FIREWORKS_API_KEY },
        cohere: { url: "https://api.cohere.ai/compatibility/v1/chat/completions", key: this.env.COHERE_API_KEY },
        openrouter: { url: "https://openrouter.ai/api/v1/chat/completions", key: this.env.OPENROUTER_API_KEY }
      };
      if (reqProv && providerUrls[reqProv]) {
        cascade = [
          { id: reqProv, url: providerUrls[reqProv].url, key: providerUrls[reqProv].key, model: reqMod },
          ...cascade
        ];
      } else {
        const prioritized = cascade.filter(c => c.model.toLowerCase() === requestedModel.toLowerCase());
        const rest = cascade.filter(c => c.model.toLowerCase() !== requestedModel.toLowerCase());
        if (prioritized.length > 0) cascade = [...prioritized, ...rest];
      }
    }

    if (!forceWorkersAiModel) {
      for (const p of cascade) {
        const k = String(p.key || "").trim();
        if (!k) continue;
        try {
          const payload = { model: p.model, messages: rawMsgs, max_tokens: maxTokens, temperature };
          if (topP !== undefined) payload.top_p = topP;
          if (presencePenalty !== undefined && p.id !== "cohere") payload.presence_penalty = presencePenalty;
          if (frequencyPenalty !== undefined && p.id !== "cohere") payload.frequency_penalty = frequencyPenalty;
          const r = await fetch(p.url, {
            method: "POST",
            headers: { "Authorization": `Bearer ${k}`, "Content-Type": "application/json" },
            body: JSON.stringify(payload)
          });
          if (r.ok) {
            const j = await r.json();
            const content = j?.choices?.[0]?.message?.content || "";
            if (content) {
              return jsonResp({
                id: j.id || `ucc-${p.id}-${Date.now()}`,
                object: "chat.completion",
                model: `${p.id}/${p.model}`,
                provider: p.id,
                choices: [{ index: 0, message: { role: "assistant", content }, finish_reason: "stop" }],
                quota
              });
            }
          }
        } catch {}
      }
    }

    // Zero-Key Built-In Cloudflare Workers AI (Gemma 4 26B A4B -> Qwen 3.8 27B -> Llama 4 Scout -> Llama 3.3 70B FP8 Fast)!
    if (this.env.AI && typeof this.env.AI.run === "function") {
      const flatMsgs = rawMsgs.map(m => ({
        role: String(m?.role || "user"),
        content: typeof m?.content === "string"
          ? m.content
          : (Array.isArray(m?.content) ? m.content.map(c => c?.text || "").join("\n") : String(m?.content || ""))
      }));
      const cfCandidates = forceWorkersAiModel
        ? [forceWorkersAiModel]
        : [
            "@cf/google/gemma-4-26b-a4b-it",
            "@cf/qwen/qwen3.8-27b",
            "@cf/meta/llama-4-scout-17b-16e-instruct",
            "@cf/meta/llama-3.3-70b-instruct-fp8-fast"
          ];
      let lastCfErr = null;
      for (const cfModelId of cfCandidates) {
        try {
          const aiRes = await this.env.AI.run(cfModelId, {
            messages: flatMsgs,
            max_tokens: Math.min(4096, maxTokens),
            temperature
          });
          const text = String(aiRes?.response || aiRes?.choices?.[0]?.message?.content || aiRes?.result?.response || "").trim();
          if (text) {
            return jsonResp({
              id: `ucc-cfai-${Date.now()}`,
              object: "chat.completion",
              model: `cloudflare/${cfModelId}`,
              provider: "cloudflare-workers-ai",
              choices: [{ index: 0, message: { role: "assistant", content: text }, finish_reason: "stop" }],
              quota
            });
          }
        } catch (err) {
          lastCfErr = err;
        }
      }
      if (lastCfErr) {
        return jsonResp({ ok: false, fallbackToLocal: true, reason: String(lastCfErr?.message || lastCfErr) }, 502);
      }
    }

    return jsonResp({ ok: false, fallbackToLocal: true, reason: "no_chat_provider_available" }, 503);
  }

  async runTurboVisionMessages(rawMsgs, maxTokens, temperature, quota) {
    let imageDataUri = "";
    const sysParts = [];
    const userTextParts = [];
    for (const m of rawMsgs) {
      const role = String(m?.role || "user").toLowerCase();
      if (typeof m?.content === "string") {
        if (role === "system") sysParts.push(m.content);
        else userTextParts.push(m.content);
      } else if (Array.isArray(m?.content)) {
        for (const c of m.content) {
          if (c?.type === "text" && c.text) {
            if (role === "system") sysParts.push(c.text);
            else userTextParts.push(c.text);
          }
          const u = c?.image_url?.url || (typeof c?.image_url === "string" ? c.image_url : "");
          if (u && !imageDataUri) imageDataUri = String(u);
        }
      }
    }

    const combinedPrompt = [sysParts.join("\n").trim(), userTextParts.join("\n").trim()]
      .filter(Boolean)
      .join("\n\n")
      .slice(0, 5000) || "Diagnose this screenshot and list exact technical fixes.";

    // Single user multimodal message (no separate system role) guarantees 100% compatibility across Groq Llama-4, Mistral Pixtral & SambaNova
    const compatVisionMsgs = imageDataUri
      ? [
          {
            role: "user",
            content: [
              { type: "text", text: combinedPrompt },
              { type: "image_url", image_url: { url: imageDataUri } }
            ]
          }
        ]
      : rawMsgs;

    const groqVisionModels = [String(this.env.GROQ_VISION_MODEL || "").trim(), "meta-llama/llama-4-scout-17b-16e-instruct", "meta-llama/llama-4-maverick-17b-128e-instruct"].filter(Boolean);
    const mistralVisionModels = [String(this.env.MISTRAL_VISION_MODEL || "").trim(), "mistral-small-latest", "pixtral-large-latest", "pixtral-12b-latest", "pixtral-12b-2409"].filter(Boolean);

    const visionCascade = [
      ...groqVisionModels.map(m => ({ id: "groq-vision", url: "https://api.groq.com/openai/v1/chat/completions", key: this.env.GROQ_API_KEY, model: m })),
      ...mistralVisionModels.map(m => ({ id: "mistral-vision", url: "https://api.mistral.ai/v1/chat/completions", key: this.env.MISTRAL_API_KEY, model: m })),
      { id: "sambanova-vision", url: "https://api.sambanova.ai/v1/chat/completions", key: this.env.SAMBANOVA_API_KEY, model: "Llama-4-Maverick-17B-128E-Instruct" },
      { id: "fireworks-vision", url: "https://api.fireworks.ai/inference/v1/chat/completions", key: this.env.FIREWORKS_API_KEY, model: "accounts/fireworks/models/llama-v3p2-11b-vision-instruct" },
      { id: "openrouter-vision", url: "https://openrouter.ai/api/v1/chat/completions", key: this.env.OPENROUTER_API_KEY, model: "google/gemini-2.5-flash" }
    ];

    const upstreamNotes = [];
    for (const p of visionCascade) {
      const k = String(p.key || "").trim();
      if (!k) continue;
      try {
        const r = await fetch(p.url, {
          method: "POST",
          headers: { "Authorization": `Bearer ${k}`, "Content-Type": "application/json" },
          body: JSON.stringify({ model: p.model, messages: compatVisionMsgs, max_tokens: maxTokens, temperature })
        });
        if (r.ok) {
          const j = await r.json();
          const content = String(j?.choices?.[0]?.message?.content || "").trim();
          if (content) {
            return jsonResp({
              id: j.id || `ucc-${p.id}-${Date.now()}`,
              object: "chat.completion",
              model: `${p.id}/${p.model}`,
              provider: p.id,
              choices: [{ index: 0, message: { role: "assistant", content }, finish_reason: "stop" }],
              quota
            });
          }
        } else {
          upstreamNotes.push(`${p.id}(${p.model}):HTTP_${r.status}`);
        }
      } catch (e) {
        upstreamNotes.push(`${p.id}(${p.model}):ERR`);
      }
    }

    // Zero-Key Cloudflare Workers AI Vision Fallback (Gemma 4 26B / Qwen 3.8 27B / Llama 4 Scout Multimodal -> Legacy Vision)
    if (this.env.AI && typeof this.env.AI.run === "function" && imageDataUri.startsWith("data:image/")) {
      for (const cfMmModel of ["@cf/google/gemma-4-26b-a4b-it", "@cf/qwen/qwen3.8-27b", "@cf/meta/llama-4-scout-17b-16e-instruct"]) {
        try {
          const mmRes = await this.env.AI.run(cfMmModel, {
            messages: compatVisionMsgs,
            max_tokens: Math.min(2048, maxTokens),
            temperature
          });
          const mmText = String(mmRes?.response || mmRes?.choices?.[0]?.message?.content || mmRes?.result?.response || "").trim();
          if (mmText) {
            return jsonResp({
              id: `ucc-cfvision-${Date.now()}`,
              object: "chat.completion",
              model: `cloudflare/${cfMmModel}`,
              provider: "cloudflare-workers-ai-vision",
              choices: [{ index: 0, message: { role: "assistant", content: mmText }, finish_reason: "stop" }],
              quota
            });
          }
        } catch (mmErr) {
          upstreamNotes.push(`${cfMmModel}:${String(mmErr?.message || mmErr).slice(0, 60)}`);
        }
      }
      const imgBytes = Array.from(base64ToUint8Array(imageDataUri));
      for (const cfModel of ["@cf/meta/llama-3.2-11b-vision-instruct", "@cf/llava-hf/llava-1.5-7b-hf"]) {
        try {
          let aiRes;
          try {
            aiRes = await this.env.AI.run(cfModel, {
              prompt: combinedPrompt.slice(0, 3500),
              image: imgBytes,
              max_tokens: maxTokens
            });
          } catch (licErr) {
            if (/agree/i.test(String(licErr?.message || licErr)) && cfModel.includes("llama-3.2")) {
              try { await this.env.AI.run(cfModel, { prompt: "agree" }); } catch {}
              aiRes = await this.env.AI.run(cfModel, {
                prompt: combinedPrompt.slice(0, 3500),
                image: imgBytes,
                max_tokens: maxTokens
              });
            } else {
              throw licErr;
            }
          }
          const text = String(aiRes?.response || aiRes?.description || aiRes?.result?.response || "").trim();
          if (text) {
            return jsonResp({
              id: `ucc-cfvision-${Date.now()}`,
              object: "chat.completion",
              model: `cloudflare/${cfModel}`,
              provider: `cloudflare-workers-ai-vision`,
              choices: [{ index: 0, message: { role: "assistant", content: text }, finish_reason: "stop" }],
              quota
            });
          }
        } catch (err) {
          upstreamNotes.push(`${cfModel}:${String(err?.message || err).slice(0, 60)}`);
        }
      }
    }

    return jsonResp({ ok: false, fallbackToLocal: true, reason: "no_vision_provider_available", upstreamNotes }, 503);
  }

  async handleTurboVision(request) {
    const cap = Math.max(20, Number(this.env.TURBO_VISION_MONTHLY_CAP || 2000));
    const quota = this.checkBurstAndMonthlyCap("vision", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason, used: quota.used, cap: quota.cap });
    }
    let body = {};
    try { body = await request.json(); } catch { return jsonResp({ ok: false, fallbackToLocal: true, reason: "invalid_json" }, 400); }

    let rawMsgs = Array.isArray(body.messages) ? body.messages : [];
    if (rawMsgs.length === 0 && body.imageDataUri) {
      rawMsgs = [
        { role: "system", content: String(body.systemPrompt || "You are Ultimate Control Center's Screenshot Vision Debugger. Give concise, actionable technical diagnostics and fixes.") },
        {
          role: "user",
          content: [
            { type: "text", text: String(body.question || "Diagnose any visual defect, HDR clipping/washout, error code, or UI issue in this screenshot.") },
            { type: "image_url", image_url: { url: String(body.imageDataUri) } }
          ]
        }
      ];
    }
    if (rawMsgs.length === 0) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "empty_vision_payload" }, 400);
    }
    const maxTokens = Math.max(64, Math.min(1200, Number(body.max_tokens || body.maxTokens || 600)));
    const temperature = Math.max(0, Math.min(1.0, Number(body.temperature ?? 0.2)));
    return this.runTurboVisionMessages(rawMsgs, maxTokens, temperature, quota);
  }

  async handleTurboSrt(request) {
    const modalSrtUrl = String(this.env.MODAL_SRT_URL || "").trim();
    const modalAuthTok = String(this.env.MODAL_AUTH_TOKEN || "").trim();
    const groqKey = String(this.env.GROQ_API_KEY || "").trim();
    const hasWorkersAi = Boolean(this.env.AI && typeof this.env.AI.run === "function");
    if (!modalSrtUrl && !groqKey && !hasWorkersAi) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "srt_backend_not_configured" });
    }
    const cap = Math.max(10, Number(this.env.TURBO_SRT_MONTHLY_CAP || 800));
    const quota = this.checkBurstAndMonthlyCap("srt", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason, used: quota.used, cap: quota.cap });
    }
    const langHint = sanitizeId(request.headers.get("X-Audio-Lang") || "auto", 10).toLowerCase();
    const contentType = request.headers.get("Content-Type") || "audio/mpeg";
    const audioBuf = await request.arrayBuffer();
    if (!audioBuf || audioBuf.byteLength < 256 || audioBuf.byteLength > 24_500_000) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "audio_size_out_of_range" });
    }

    if (modalSrtUrl) {
      try {
        const mHeaders = { "Content-Type": contentType, "X-Audio-Lang": langHint };
        if (modalAuthTok) mHeaders["Authorization"] = `Bearer ${modalAuthTok}`;
        const mr = await fetch(modalSrtUrl, { method: "POST", headers: mHeaders, body: audioBuf });
        if (mr.ok) {
          const mj = await mr.json().catch(() => null);
          const msrt = String(mj?.srt || "");
          if (msrt.includes("-->")) {
            return jsonResp({
              ok: true,
              provider: "ucc-edge-modal-gpu-whisper-v3-turbo",
              detectedLanguage: String(mj?.detectedLanguage || langHint || "auto"),
              srt: msrt,
              quota
            });
          }
        }
      } catch {}
    }

    if (groqKey) {
      try {
        const ext = contentType.includes("wav") ? "wav" : "mp3";
        const form = new FormData();
        form.append("file", new Blob([audioBuf], { type: contentType }), `track.${ext}`);
        form.append("model", "whisper-large-v3-turbo");
        form.append("response_format", "verbose_json");
        if (langHint && langHint !== "auto" && langHint.length === 2) {
          form.append("language", langHint);
        }
        const r = await fetch("https://api.groq.com/openai/v1/audio/transcriptions", {
          method: "POST",
          headers: { "Authorization": `Bearer ${groqKey}` },
          body: form
        });
        if (r.ok) {
          const j = await r.json();
          const srt = buildSrtFromSegments(j?.segments, j?.text);
          if (srt.includes("-->")) {
            return jsonResp({
              ok: true,
              provider: "ucc-edge-groq-whisper-v3-turbo",
              detectedLanguage: String(j?.language || langHint || "auto"),
              srt,
              quota
            });
          }
        }
      } catch {}
    }

    if (hasWorkersAi && audioBuf.byteLength <= 12_000_000) {
      try {
        const aiInput = { audio: arrayBufferToBase64(audioBuf) };
        if (langHint && langHint !== "auto") aiInput.language = langHint.slice(0, 2);
        const aiRes = await this.env.AI.run("@cf/openai/whisper-large-v3-turbo", aiInput);
        if (typeof aiRes?.vtt === "string" && aiRes.vtt.includes("-->")) {
          const lines = aiRes.vtt.replace(/^WEBVTT\s*/i, "").trim().split(/\r?\n/);
          const srt = lines.map(l => l.replace(/(\d{2}:\d{2}:\d{2})\.(\d{3})/g, "$1,$2")).join("\n");
          return jsonResp({ ok: true, provider: "cloudflare-workers-ai-whisper-v3-turbo", srt, quota });
        }
        const srt = buildSrtFromSegments(aiRes?.segments, aiRes?.text);
        if (srt.includes("-->")) {
          return jsonResp({ ok: true, provider: "cloudflare-workers-ai-whisper-v3-turbo", srt, quota });
        }
      } catch (err) {
        return jsonResp({ ok: false, fallbackToLocal: true, reason: String(err?.message || err) });
      }
    }

    return jsonResp({ ok: false, fallbackToLocal: true, reason: "srt_upstream_unavailable" });
  }

  async handleTurboDemucs(request) {
    const modalDemucsUrl = String(this.env.MODAL_DEMUCS_URL || "").trim();
    const modalAuthTok = String(this.env.MODAL_AUTH_TOKEN || "").trim();
    const hfToken = String(this.env.HF_TOKEN || "").trim();
    const cap = Math.max(10, Number(this.env.TURBO_DEMUCS_MONTHLY_CAP || 600));
    const quota = this.checkBurstAndMonthlyCap("demucs", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason, used: quota.used, cap: quota.cap }, 429);
    }

    const contentType = request.headers.get("Content-Type") || "audio/mpeg";
    const audioBuf = await request.arrayBuffer();
    if (!audioBuf || audioBuf.byteLength < 1024 || audioBuf.byteLength > 24_500_000) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "audio_size_out_of_range" }, 400);
    }

    // Tier 1: Modal Serverless GPU HTDemucs (when workspace active)
    if (modalDemucsUrl) {
      try {
        const mHeaders = { "Content-Type": contentType };
        if (modalAuthTok) mHeaders["Authorization"] = `Bearer ${modalAuthTok}`;
        const mr = await fetch(modalDemucsUrl, { method: "POST", headers: mHeaders, body: audioBuf });
        if (mr.ok) {
          const outBuf = await mr.arrayBuffer();
          if (outBuf && outBuf.byteLength > 4096) {
            return new Response(outBuf, {
              status: 200,
              headers: {
                "Content-Type": "audio/mpeg",
                "Cache-Control": "no-store",
                "Access-Control-Allow-Origin": "*",
                "X-Demucs-Provider": "modal-gpu-htdemucs"
              }
            });
          }
        }
      } catch {}
    }

    // Tier 2: Hugging Face ZeroGPU A10G `UVR-MDX-NET-Inst_HQ_3.onnx` Neural Stem Separator (~9s!)
    const hfHeaders = hfToken ? { "Authorization": `Bearer ${hfToken}` } : {};
    const ext = contentType.includes("wav") ? "wav" : (contentType.includes("flac") ? "flac" : "mp3");
    const spaceCandidates = [
      {
        host: "https://thestinger-uvr5-ui.hf.space",
        callPath: "/gradio_api/call/mdxnet_separator",
        buildData: (upPath) => [
          { path: upPath, meta: { _type: "gradio.FileData" } },
          "UVR-MDX-NET-Inst_HQ_3.onnx",
          "mp3",
          1024,
          256,
          true,
          0.25,
          1,
          0.9,
          0.7,
          "Instrumental"
        ],
        providerId: "hf-zerogpu-uvr-mdx-hq3"
      },
      {
        host: "https://r3gm-audio-separator.hf.space",
        callPath: "/gradio_api/call/sound_separate",
        buildData: (upPath) => [
          { path: upPath, meta: { _type: "gradio.FileData" } },
          ["background"],
          false,
          false,
          false,
          false,
          0.15, 0.7, 0.8, 0.2, 0.0, 0.0, -15, 4.0, 1.0, 100, 0,
          120, 11000, 0.1, 0.5, 0.25, -15, 4.0, 15, 60, 0,
          "MP3"
        ],
        providerId: "hf-zerogpu-audio-separator"
      }
    ];

    for (const sp of spaceCandidates) {
      try {
        const upForm = new FormData();
        upForm.append("files", new Blob([audioBuf], { type: contentType }), `track.${ext}`);
        const upResp = await fetch(`${sp.host}/gradio_api/upload`, {
          method: "POST",
          headers: hfHeaders,
          body: upForm
        });
        if (!upResp.ok) continue;
        const upPaths = await upResp.json();
        if (!Array.isArray(upPaths) || !upPaths[0]) continue;

        const callResp = await fetch(`${sp.host}${sp.callPath}`, {
          method: "POST",
          headers: { ...hfHeaders, "Content-Type": "application/json" },
          body: JSON.stringify({ data: sp.buildData(upPaths[0]) })
        });
        if (!callResp.ok) continue;
        const callJson = await callResp.json();
        const eventId = String(callJson?.event_id || "").trim();
        if (!eventId) continue;

        const sseResp = await fetch(`${sp.host}${sp.callPath}/${encodeURIComponent(eventId)}`, {
          method: "GET",
          headers: hfHeaders
        });
        if (!sseResp.ok) continue;
        const sseText = await sseResp.text();
        let fileUrl = "";
        for (const line of sseText.split(/\r?\n/)) {
          if (!line.startsWith("data:")) continue;
          try {
            const arr = JSON.parse(line.slice(5).trim());
            if (Array.isArray(arr)) {
              for (const item of arr) {
                const u = String(item?.url || (item?.path ? `${sp.host}/gradio_api/file=${item.path}` : "") || "");
                if (u && (u.toLowerCase().includes("inst") || u.toLowerCase().includes("background") || arr.length === 1 || !fileUrl)) {
                  fileUrl = u;
                }
              }
            }
          } catch {}
        }

        if (fileUrl) {
          const dlResp = await fetch(fileUrl, { headers: hfHeaders });
          if (dlResp.ok) {
            const mp3Buf = await dlResp.arrayBuffer();
            if (mp3Buf && mp3Buf.byteLength > 4096) {
              return new Response(mp3Buf, {
                status: 200,
                headers: {
                  "Content-Type": "audio/mpeg",
                  "Cache-Control": "no-store",
                  "Access-Control-Allow-Origin": "*",
                  "X-Demucs-Provider": sp.providerId
                }
              });
            }
          }
        }
      } catch {}
    }

    return jsonResp({ ok: false, fallbackToLocal: true, reason: "demucs_cloud_gpu_unavailable" }, 503);
  }

  async handleTurboTranslate(request) {
    const cap = Math.max(20, Number(this.env.TURBO_TRANSLATE_MONTHLY_CAP || 4000));
    const quota = this.checkBurstAndMonthlyCap("translate", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason, used: quota.used, cap: quota.cap }, 429);
    }
    let body = {};
    try { body = await request.json(); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
    const targetLang = String(body.targetLang || "tr").trim().toLowerCase();
    const langNames = {
      de: "German (Deutsch)", tr: "Turkish (Türkçe)", en: "English",
      fr: "French (Français)", es: "Spanish (Español)", it: "Italian (Italiano)",
      pt: "Portuguese (Português)", nl: "Dutch (Nederlands)", pl: "Polish (Polski)",
      ru: "Russian", ja: "Japanese", ko: "Korean", ar: "Arabic"
    };
    const langName = langNames[targetLang] || targetLang.toUpperCase();

    let prompt = "";
    const isSrt = typeof body.srt === "string" && body.srt.trim().length > 0;
    if (isSrt) {
      prompt = `Translate the subtitle lines below into natural, idiomatic ${langName}. Keep ALL SRT sequence numbers and timecode lines (00:00:00,000 --> 00:00:00,000) 100% identical. Output ONLY the valid SRT content with zero markdown fences:\n\n${body.srt.slice(0, 22000)}`;
    } else if (Array.isArray(body.items) && body.items.length > 0) {
      const slice = body.items.slice(0, 120).map(s => String(s || ""));
      prompt = `Translate this JSON array of PC gaming / media UI strings into natural, concise ${langName}. Keep technical terms (HDR, VRR, FPS, VRAM, DLSS, FSR, XeSS, OptiScaler, RTSS, WASAPI, FLAC, Steam, GOG, Epic, Tailscale, LiveKit, WebRTC, MKV, SRT) intact. Return ONLY a valid JSON object mapping each exact English input string to its ${langName} translation, with zero markdown fences:\n${JSON.stringify(slice)}`;
    } else {
      return jsonResp({ ok: false, error: "Provide srt string or items array." }, 400);
    }

    const fakeReq = new Request(request.url, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        max_tokens: 4096,
        temperature: 0.15,
        messages: [
          { role: "system", content: "You are a precise software & cinema localization engine. Return only the requested output with zero extra commentary." },
          { role: "user", content: prompt }
        ]
      })
    });
    const chatResp = await this.handleTurboChat(fakeReq);
    if (!chatResp.ok) return chatResp;
    const chatJson = await chatResp.json();
    let content = String(chatJson?.choices?.[0]?.message?.content || "").trim();
    content = content.replace(/^```(?:json|srt)?\s*/i, "").replace(/\s*```$/i, "").trim();

    if (isSrt) {
      return jsonResp({ ok: true, targetLang, provider: chatJson?.provider || "edge-turbo", srt: content, quota });
    }
    try {
      const translations = JSON.parse(content);
      return jsonResp({ ok: true, targetLang, provider: chatJson?.provider || "edge-turbo", translations, quota });
    } catch {
      return jsonResp({ ok: false, error: "Model returned non-JSON translation output", raw: content.slice(0, 500) }, 502);
    }
  }

  async handleTurboPdfOcr(request) {
    const llamaKey = String(this.env.LLAMA_CLOUD_API_KEY || "").trim();
    if (!llamaKey) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "llamaparse_not_configured" });
    }
    const cap = Math.max(10, Number(this.env.TURBO_OCR_MONTHLY_CAP || 600));
    const quota = this.checkBurstAndMonthlyCap("ocr_pdf", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason, used: quota.used, cap: quota.cap });
    }

    const pdfBuf = await request.arrayBuffer();
    if (!pdfBuf || pdfBuf.byteLength < 64 || pdfBuf.byteLength > 16_000_000) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: "pdf_size_out_of_range" }, 400);
    }
    const fileName = sanitizeId(request.headers.get("X-File-Name") || "manual", 48) + ".pdf";

    for (const base of ["https://api.cloud.llamaindex.ai", "https://api.cloud.eu.llamaindex.ai"]) {
      try {
        const form = new FormData();
        form.append("file", new Blob([pdfBuf], { type: "application/pdf" }), fileName);
        const upResp = await fetch(`${base}/api/v1/parsing/upload`, {
          method: "POST",
          headers: { "Authorization": `Bearer ${llamaKey}`, "Accept": "application/json" },
          body: form
        });
        if (upResp.status === 401 || upResp.status === 403) continue;
        if (!upResp.ok) break;
        const upJson = await upResp.json();
        const jobId = String(upJson?.id || "").trim();
        if (!jobId) break;

        const deadline = Date.now() + 24_000;
        while (Date.now() < deadline) {
          await new Promise(res => setTimeout(res, 900));
          const stResp = await fetch(`${base}/api/v1/parsing/job/${encodeURIComponent(jobId)}`, {
            headers: { "Authorization": `Bearer ${llamaKey}`, "Accept": "application/json" }
          });
          if (!stResp.ok) break;
          const stJson = await stResp.json();
          const st = String(stJson?.status || "").toUpperCase();
          if (st === "SUCCESS") {
            const mdResp = await fetch(`${base}/api/v1/parsing/job/${encodeURIComponent(jobId)}/result/markdown`, {
              headers: { "Authorization": `Bearer ${llamaKey}`, "Accept": "application/json" }
            });
            if (mdResp.ok) {
              const mdJson = await mdResp.json();
              const markdown = String(mdJson?.markdown || "").trim();
              if (markdown) {
                return jsonResp({
                  ok: true,
                  provider: "llamaparse-cloud-ocr",
                  jobId,
                  markdown: markdown.slice(0, 32000),
                  quota
                });
              }
            }
            break;
          }
          if (st === "ERROR" || st === "CANCELED") break;
        }
      } catch {}
    }

    return jsonResp({ ok: false, fallbackToLocal: true, reason: "llamaparse_timeout_or_unavailable" });
  }

  async handleTurboTts(request) {
    const cap = Math.max(20, Number(this.env.TURBO_TTS_MONTHLY_CAP || 4000));
    const quota = this.checkBurstAndMonthlyCap("tts", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason });
    }
    let body = {};
    try { body = await request.json(); } catch { return jsonResp({ ok: false, fallbackToLocal: true, reason: "invalid_json" }, 400); }
    const text = String(body.text || "").trim().slice(0, 1200);
    const lang = sanitizeId(body.lang || "en", 8).toLowerCase();
    const rate = Math.max(-5, Math.min(5, Number(body.rate ?? 1)));
    const speedFactor = Number.isFinite(Number(body.speed))
      ? Math.max(0.65, Math.min(1.4, Number(body.speed)))
      : (rate === 0 || rate === 1 ? 1.0 : Math.max(0.65, Math.min(1.4, 1.0 + ((rate > 1 ? rate - 1 : rate) * 0.08))));
    const cartesiaSpeed = rate <= -4 ? "slowest" : (rate <= -2 ? "slow" : (rate >= 4 ? "fastest" : (rate >= 2 ? "fast" : "normal")));
    if (!text) return jsonResp({ ok: false, fallbackToLocal: true, reason: "empty_text" }, 400);

    // 1. Cartesia Sonic-3.6 SSM (<90ms streaming MP3 in EN/TR/DE, with graceful sonic-2 fallback)
    const cartesiaKey = String(this.env.CARTESIA_API_KEY || "").trim();
    if (cartesiaKey) {
      const voiceId = String(this.env.CARTESIA_VOICE_ID || "694f9389-aac1-45b6-b726-9d9369183238");
      const preferredModel = String(this.env.CARTESIA_MODEL || "sonic-3.6");
      const supportedLangs = ["en", "tr", "de", "fr", "es", "pt", "it", "ja", "ko", "zh", "ru", "nl", "pl", "sv", "hi"];
      const numericSpeed = Math.max(0.6, Math.min(1.5, speedFactor));
      const cartesiaAttempts = [
        {
          modelId: preferredModel,
          apiVer: "2026-08-14",
          body: {
            model_id: preferredModel,
            transcript: text,
            voice: { mode: "id", id: voiceId },
            language: supportedLangs.includes(lang) ? lang : "en",
            generation_config: { speed: numericSpeed, volume: 1.0 },
            output_format: { container: "mp3", bit_rate: 128000, sample_rate: 44100 }
          }
        },
        {
          modelId: "sonic-2",
          apiVer: "2024-06-10",
          body: {
            model_id: "sonic-2",
            transcript: text,
            voice: cartesiaSpeed === "normal"
              ? { mode: "id", id: voiceId }
              : { mode: "id", id: voiceId, __experimental_controls: { speed: cartesiaSpeed } },
            language: supportedLangs.includes(lang) ? lang : "en",
            output_format: { container: "mp3", bit_rate: 128000, sample_rate: 44100 }
          }
        }
      ];
      for (const att of cartesiaAttempts) {
        try {
          const r = await fetch("https://api.cartesia.ai/tts/bytes", {
            method: "POST",
            headers: {
              "Authorization": `Bearer ${cartesiaKey}`,
              "X-API-Key": cartesiaKey,
              "Cartesia-Version": att.apiVer,
              "Content-Type": "application/json"
            },
            body: JSON.stringify(att.body)
          });
          if (r.ok) {
            return new Response(r.body, { headers: { "Content-Type": "audio/mpeg", "X-Tts-Provider": `cartesia-${att.modelId}` } });
          }
        } catch {}
      }
    }

    // 2. ElevenLabs v4 Turbo -> Flash v2.5 Fallback (Multilingual EN/TR/DE)
    const elevenKey = String(this.env.ELEVENLABS_API_KEY || "").trim();
    if (elevenKey) {
      const voiceId = String(this.env.ELEVENLABS_VOICE_ID || "JBFqnCBsd6RMkjVDRZzb");
      for (const elModelId of ["eleven_v4_turbo", "eleven_flash_v2_5"]) {
        try {
          const elPayload = Math.abs(speedFactor - 1.0) > 0.01
            ? { text, model_id: elModelId, voice_settings: { stability: 0.5, similarity_boost: 0.75, speed: Math.max(0.7, Math.min(1.2, speedFactor)) } }
            : { text, model_id: elModelId };
          const r = await fetch(`https://api.elevenlabs.io/v1/text-to-speech/${encodeURIComponent(voiceId)}`, {
            method: "POST",
            headers: { "xi-api-key": elevenKey, "Content-Type": "application/json", "Accept": "audio/mpeg" },
            body: JSON.stringify(elPayload)
          });
          if (r.ok) {
            return new Response(r.body, { headers: { "Content-Type": "audio/mpeg", "X-Tts-Provider": `elevenlabs-${elModelId}` } });
          }
        } catch {}
      }
    }

    // 3. Deepgram Aura-2 (English & German)
    const dgKey = String(this.env.DEEPGRAM_API_KEY || "").trim();
    if (dgKey && (lang === "en" || lang === "de" || lang === "auto")) {
      try {
        const auraModel = lang === "de" ? "aura-2-viktoria-de" : "aura-2-thalia-en";
        const r = await fetch(`https://api.deepgram.com/v1/speak?model=${auraModel}&encoding=mp3`, {
          method: "POST",
          headers: { "Authorization": `Token ${dgKey}`, "Content-Type": "application/json" },
          body: JSON.stringify({ text })
        });
        if (r.ok) {
          return new Response(r.body, { headers: { "Content-Type": "audio/mpeg", "X-Tts-Provider": "deepgram-aura-2" } });
        }
      } catch {}
    }

    return jsonResp({ ok: false, fallbackToLocal: true, reason: "use_local_neural_or_sapi" });
  }

  async handleTurboExtract(request) {
    const cap = Math.max(20, Number(this.env.TURBO_EXTRACT_MONTHLY_CAP || 2500));
    const quota = this.checkBurstAndMonthlyCap("extract", cap);
    if (!quota.allowed) {
      return jsonResp({ ok: false, fallbackToLocal: true, reason: quota.reason });
    }
    let body = {};
    try { body = await request.json(); } catch { return jsonResp({ ok: false, fallbackToLocal: true, reason: "invalid_json" }, 400); }
    const targetUrl = String(body.url || "").trim();
    const query = String(body.query || "").trim();

    // 1. Firecrawl Clean Markdown Scrape
    const fcKey = String(this.env.FIRECRAWL_API_KEY || "").trim();
    if (fcKey && targetUrl.startsWith("http")) {
      try {
        const r = await fetch("https://api.firecrawl.dev/v1/scrape", {
          method: "POST",
          headers: { "Authorization": `Bearer ${fcKey}`, "Content-Type": "application/json" },
          body: JSON.stringify({ url: targetUrl, formats: ["markdown"], onlyMainContent: true })
        });
        if (r.ok) {
          const j = await r.json();
          const md = String(j?.data?.markdown || "").trim();
          if (md) return jsonResp({ ok: true, provider: "firecrawl", url: targetUrl, markdown: md, quota });
        }
      } catch {}
    }

    // 2. Tavily Extract / Search
    const tvKey = String(this.env.TAVILY_API_KEY || "").trim();
    if (tvKey && (targetUrl || query)) {
      try {
        if (targetUrl.startsWith("http")) {
          const r = await fetch("https://api.tavily.com/extract", {
            method: "POST",
            headers: { "Authorization": `Bearer ${tvKey}`, "Content-Type": "application/json" },
            body: JSON.stringify({ urls: [targetUrl] })
          });
          if (r.ok) {
            const j = await r.json();
            const raw = String(j?.results?.[0]?.raw_content || "").trim();
            if (raw) return jsonResp({ ok: true, provider: "tavily-extract", url: targetUrl, markdown: raw.slice(0, 24000), quota });
          }
        } else if (query) {
          const r = await fetch("https://api.tavily.com/search", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ api_key: tvKey, query, include_answer: true, max_results: 5 })
          });
          if (r.ok) {
            const j = await r.json();
            const md = [j?.answer ? `Summary: ${j.answer}` : "", ...(j?.results || []).map(x => `### ${x.title}\n${x.url}\n${x.content}`)].filter(Boolean).join("\n\n");
            if (md) return jsonResp({ ok: true, provider: "tavily-search", query, markdown: md, quota });
          }
        }
      } catch {}
    }

    // 3. Exa Neural Contents / Search
    const exaKey = String(this.env.EXA_API_KEY || "").trim();
    if (exaKey && (targetUrl || query)) {
      try {
        const endpoint = targetUrl.startsWith("http") ? "https://api.exa.ai/contents" : "https://api.exa.ai/search";
        const reqBody = targetUrl.startsWith("http")
          ? { urls: [targetUrl], text: true }
          : { query, numResults: 5, contents: { text: true } };
        const r = await fetch(endpoint, {
          method: "POST",
          headers: { "x-api-key": exaKey, "Content-Type": "application/json" },
          body: JSON.stringify(reqBody)
        });
        if (r.ok) {
          const j = await r.json();
          const md = (j?.results || []).map(x => `### ${x.title || x.url}\n${x.url}\n${String(x.text || "").slice(0, 5000)}`).join("\n\n");
          if (md) return jsonResp({ ok: true, provider: "exa", markdown: md, quota });
        }
      } catch {}
    }

    // 4. Anchor Browser Headless JS-Rendered Webpage Fetch (Tier-4 Anti-Bot SPA Fallback)
    const anchorKey = String(this.env.ANCHOR_API_KEY || "").trim();
    if (anchorKey && (targetUrl.startsWith("https://") || targetUrl.startsWith("http://"))) {
      try {
        const parsed = new URL(targetUrl);
        if (!["localhost", "127.0.0.1", "0.0.0.0"].includes(parsed.hostname)) {
          const r = await fetch("https://api.anchorbrowser.io/v1/tools/fetch-webpage", {
            method: "POST",
            headers: { "anchor-api-key": anchorKey, "Content-Type": "application/json" },
            body: JSON.stringify({ url: targetUrl, format: "markdown" })
          });
          if (r.ok) {
            const rawTxt = await r.text();
            let md = rawTxt.trim();
            if (md.startsWith("{")) {
              try {
                const j = JSON.parse(md);
                md = String(j?.data?.markdown || j?.data?.content || j?.markdown || j?.content || "").trim();
              } catch {}
            }
            if (md.length > 40) {
              return jsonResp({ ok: true, provider: "anchor-browser-headless", url: targetUrl, markdown: md.slice(0, 24000), quota });
            }
          }
        }
      } catch {}
    }

    // 5. Zero-Key Edge Clean HTML -> Markdown Reader
    if (targetUrl.startsWith("https://") || targetUrl.startsWith("http://")) {
      try {
        const parsed = new URL(targetUrl);
        if (!["localhost", "127.0.0.1", "0.0.0.0"].includes(parsed.hostname)) {
          const r = await fetch(targetUrl, {
            headers: { "User-Agent": "Mozilla/5.0 (compatible; UCC-EdgeGuideReader/10.25)", "Accept": "text/html,application/xhtml+xml,text/plain" }
          });
          if (r.ok) {
            const html = await r.text();
            const md = stripHtmlToCleanMarkdown(html, targetUrl);
            if (md.length > 40) {
              return jsonResp({ ok: true, provider: "cloudflare-edge-zero-key-reader", url: targetUrl, markdown: md, quota });
            }
          }
        }
      } catch (err) {
        return jsonResp({ ok: false, fallbackToLocal: true, reason: String(err?.message || err) });
      }
    }

    return jsonResp({ ok: false, fallbackToLocal: true, reason: "extract_unavailable" });
  }

  async handleLiveKitToken(request, roomId) {
    let body = {};
    try { body = await request.json(); } catch {}
    const peerId = sanitizeId(body.peerId || crypto.randomUUID().slice(0, 10), 28);
    const nickname = String(body.nickname || "Friend").slice(0, 40);
    const peerCount = Math.max(1, Number(body.peerCount || this.getActivePeers().length || 2));

    const lkUrl = String(this.env.LIVEKIT_URL || "").trim();
    const lkKey = String(this.env.LIVEKIT_API_KEY || "").trim();
    const lkSecret = String(this.env.LIVEKIT_API_SECRET || "").trim();

    if (!lkUrl || !lkKey || !lkSecret) {
      return jsonResp({
        ok: true,
        sfuAvailable: false,
        recommendedTopology: "p2p_cloudflare_turn_tls443",
        peerCount,
        note: "LiveKit SFU credentials not bound on Worker; using built-in P2P WebRTC over Cloudflare TURN TLS 443."
      });
    }

    const jwt = await mintLiveKitJwt(lkKey, lkSecret, `ucc_${roomId}`, peerId, nickname, 21600);
    return jsonResp({
      ok: true,
      sfuAvailable: true,
      recommendedTopology: peerCount >= 3 ? "livekit_sfu_multi_friend" : "p2p_or_livekit_sfu",
      livekitUrl: lkUrl,
      roomName: `ucc_${roomId}`,
      identity: peerId,
      token: jwt,
      expiresInSec: 21600
    });
  }

  async verifyRoomOrUnkeyToken(token) {
    const clean = String(token || "").trim();
    if (clean.length < 8) return false;
    if (this.verifyOrClaimRoomToken(clean)) return true;

    const now = Date.now();
    try {
      this.ctx.storage.sql.exec("DELETE FROM friend_tokens WHERE expires_at <= ?", now);
      const hashed = await sha256Hex(clean);
      const ftRows = this.ctx.storage.sql
        .exec(
          "SELECT expires_at FROM friend_tokens WHERE (token_hash = ? OR token_hash = ?) AND expires_at > ? LIMIT 1",
          clean,
          hashed,
          now
        )
        .toArray();
      if (ftRows.length > 0) return true;
    } catch {}

    const unkeyRoot = String(this.env.UNKEY_ROOT_KEY || "").trim();
    const unkeyApiId = String(this.env.UNKEY_API_ID || "").trim();
    if (unkeyRoot && clean.length >= 12) {
      try {
        const r2 = await fetch("https://api.unkey.com/v2/keys.verifyKey", {
          method: "POST",
          headers: { "Authorization": `Bearer ${unkeyRoot}`, "Content-Type": "application/json" },
          body: JSON.stringify({ key: clean })
        });
        if (r2.ok) {
          const j2 = await r2.json();
          if (j2?.data?.valid === true || j2?.valid === true) return true;
        } else if (r2.status === 404) {
          const reqObj = unkeyApiId ? { key: clean, apiId: unkeyApiId } : { key: clean };
          const r1 = await fetch("https://api.unkey.dev/v1/keys.verifyKey", {
            method: "POST",
            headers: { "Authorization": `Bearer ${unkeyRoot}`, "Content-Type": "application/json" },
            body: JSON.stringify(reqObj)
          });
          if (r1.ok) {
            const j1 = await r1.json();
            if (j1?.valid === true) return true;
          }
        }
      } catch {}
    }
    return false;
  }

  async fetch(request) {
    const url = new URL(request.url);
    const isGlobalHotConfigRoom = /\/room\/global_hot_config(\/|$)/i.test(url.pathname);

    if (url.pathname.endsWith("/hot-config") && request.method === "GET") {
      return jsonResp({
        ok: true,
        source: "cloudflare-durable-object",
        flags: this.getJsonKv("hot_config") || {
          enableCloudTurboChat: true,
          enableCloudTurboStt: true,
          enableCloudTurboSearch: true,
          enableCloudTurboExtract: true,
          preferLiveKitSfuAbovePeers: 3,
          disabledScrapers: [],
          maintenanceBanner: ""
        },
        serverTimeMs: Date.now()
      });
    }

    if (isGlobalHotConfigRoom) {
      if (url.pathname.endsWith("/hot-config") && request.method === "PUT") {
        if (!verifyHotConfigAdminToken(request, this.env)) {
          return jsonResp({ ok: false, error: "Forbidden: valid HOT_CONFIG_ADMIN_TOKEN is required to modify global_hot_config." }, 403);
        }
        let body = {};
        try { body = await request.json(); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
        const flagsToStore = (body && typeof body.flags === "object" && body.flags !== null && !Array.isArray(body.flags)) ? body.flags : body;
        this.putKvSafe("hot_config", flagsToStore);
        return jsonResp({ ok: true, saved: true, scope: "global_hot_config", flags: flagsToStore, serverTimeMs: Date.now() });
      }
      return jsonResp({ ok: false, error: "Forbidden on global_hot_config." }, 403);
    }

    if (/\/room\/ucc_canary_probe\/canary-ping$/i.test(url.pathname) && request.method === "POST" && request.headers.get("X-Internal-Canary") === "1") {
      const t0 = Date.now();
      const probeVal = `probe_${t0}`;
      this.ctx.storage.sql.exec("INSERT OR REPLACE INTO room_kv (k, v, updated_at) VALUES (?, ?, ?)", "__canary_probe", probeVal, t0);
      const row = this.ctx.storage.sql.exec("SELECT v FROM room_kv WHERE k = ?", "__canary_probe").toArray()[0];
      this.ctx.storage.sql.exec("DELETE FROM room_kv WHERE k = ?", "__canary_probe");
      const ok = String(row?.v || "") === probeVal;
      return jsonResp({ ok, doSqliteHealthy: ok, latencyMs: Date.now() - t0, serverTimeMs: Date.now() });
    }

    const authHdr = request.headers.get("Authorization") || "";
    const bearerTok = authHdr.toLowerCase().startsWith("bearer ") ? authHdr.slice(7).trim() : "";
    const token = (request.headers.get("X-Room-Token") || bearerTok || url.searchParams.get("token") || "").trim();
    if (!(await this.verifyRoomOrUnkeyToken(token))) {
      return jsonResp({ ok: false, error: "Invalid or missing room token (min 8 chars)." }, 401);
    }

    // WebSocket Upgrade for <50 ms live presence, watch-party sync & WebRTC signaling
    if (request.headers.get("Upgrade")?.toLowerCase() === "websocket") {
      const peerId = sanitizeId(url.searchParams.get("peerId") || crypto.randomUUID().slice(0, 12), 24);
      const nick = String(url.searchParams.get("nick") || "Friend").slice(0, 40);
      const pair = new WebSocketPair();
      const [client, server] = Object.values(pair);
      this.ctx.acceptWebSocket(server, [peerId]);

      this.ctx.storage.sql.exec(
        "INSERT OR REPLACE INTO peers (peer_id, nickname, activity, fps, gpu, last_seen) VALUES (?, ?, ?, 0, '', ?)",
        peerId,
        nick,
        "Online in Cloud Party",
        Date.now()
      );

      const snapshot = {
        type: "snapshot",
        serverTimeMs: Date.now(),
        selfPeerId: peerId,
        peers: this.getActivePeers(),
        watchState: this.getJsonKv("watch_state"),
        lobbyState: this.getJsonKv("lobby_state"),
        torrentState: this.getJsonKv("torrent_state")
      };
      try { server.send(JSON.stringify(snapshot)); } catch {}
      this.broadcast({ type: "peers_update", serverTimeMs: Date.now(), peers: this.getActivePeers() }, server);
      return new Response(null, { status: 101, webSocket: client });
    }

    // WebRTC STUN + CGNAT TURN (TLS 443) ICE Server Discovery
    if (url.pathname.endsWith("/ice-config") && request.method === "GET") {
      return this.handleIceConfig();
    }

    // Room-Token Cloud Turbo Proxy: Chat, Vision, Models, STT, Movie .SRT, TTS, Search, Extract, PDF OCR, Alert Email & LiveKit SFU
    if ((url.pathname.endsWith("/turbo/chat") || url.pathname.endsWith("/turbo/chat/completions")) && request.method === "POST") {
      return this.handleTurboChat(request);
    }
    if (url.pathname.endsWith("/turbo/vision") && request.method === "POST") {
      return this.handleTurboVision(request);
    }
    if (url.pathname.endsWith("/turbo/models") && request.method === "GET") {
      const models = [
        { id: "ucc-turbo-auto", object: "model", owned_by: "ucc-edge-cascade" },
        { id: "ucc-turbo-vision", object: "model", owned_by: "ucc-edge-vision-cascade" }
      ];
      if (String(this.env.CEREBRAS_API_KEY || "").trim()) {
        models.push(
          { id: "cerebras/qwen-3-32b", object: "model", owned_by: "cerebras" },
          { id: "cerebras/llama-4-scout-17b-16e-instruct", object: "model", owned_by: "cerebras" },
          { id: "cerebras/llama-3.3-70b", object: "model", owned_by: "cerebras" }
        );
      }
      if (String(this.env.GROQ_API_KEY || "").trim()) {
        models.push(
          { id: "groq/meta-llama/llama-4-maverick-17b-128e-instruct", object: "model", owned_by: "groq" },
          { id: "groq/meta-llama/llama-4-scout-17b-16e-instruct", object: "model", owned_by: "groq" },
          { id: "groq/qwen/qwen3-32b", object: "model", owned_by: "groq" },
          { id: "groq/llama-3.3-70b-versatile", object: "model", owned_by: "groq" }
        );
      }
      if (String(this.env.SAMBANOVA_API_KEY || "").trim()) {
        models.push(
          { id: "sambanova/Llama-4-Maverick-17B-128E-Instruct", object: "model", owned_by: "sambanova" },
          { id: "sambanova/DeepSeek-V3-0324", object: "model", owned_by: "sambanova" },
          { id: "sambanova/DeepSeek-R1", object: "model", owned_by: "sambanova" },
          { id: "sambanova/Meta-Llama-3.3-70B-Instruct", object: "model", owned_by: "sambanova" }
        );
      }
      if (String(this.env.MISTRAL_API_KEY || "").trim()) {
        models.push(
          { id: "mistral/mistral-medium-latest", object: "model", owned_by: "mistral" },
          { id: "mistral/mistral-large-latest", object: "model", owned_by: "mistral" },
          { id: "mistral/codestral-latest", object: "model", owned_by: "mistral" },
          { id: "mistral/mistral-small-latest", object: "model", owned_by: "mistral" }
        );
      }
      if (String(this.env.COHERE_API_KEY || "").trim()) {
        models.push({ id: "cohere/command-a-03-2025", object: "model", owned_by: "cohere" });
      }
      if (String(this.env.OPENROUTER_API_KEY || "").trim()) {
        models.push({ id: "openrouter/google/gemini-2.5-flash", object: "model", owned_by: "openrouter" });
      }
      models.push(
        { id: "cloudflare/@cf/google/gemma-4-26b-a4b-it", object: "model", owned_by: "cloudflare-workers-ai" },
        { id: "cloudflare/@cf/qwen/qwen3.8-27b", object: "model", owned_by: "cloudflare-workers-ai" },
        { id: "cloudflare/@cf/meta/llama-4-scout-17b-16e-instruct", object: "model", owned_by: "cloudflare-workers-ai" },
        { id: "cloudflare/@cf/meta/llama-3.3-70b-instruct-fp8-fast", object: "model", owned_by: "cloudflare-workers-ai" }
      );
      return jsonResp({ object: "list", data: models });
    }
    if (url.pathname.endsWith("/turbo/stt") && request.method === "POST") {
      return this.handleTurboStt(request);
    }
    if (url.pathname.endsWith("/turbo/srt") && request.method === "POST") {
      return this.handleTurboSrt(request);
    }
    if (url.pathname.endsWith("/turbo/demucs") && request.method === "POST") {
      return this.handleTurboDemucs(request);
    }
    if (url.pathname.endsWith("/turbo/translate") && request.method === "POST") {
      return this.handleTurboTranslate(request);
    }
    if (url.pathname.endsWith("/canary-ping") && request.method === "POST") {
      const t0 = Date.now();
      const probeVal = `probe_${t0}`;
      this.ctx.storage.sql.exec("INSERT OR REPLACE INTO room_kv (k, v, updated_at) VALUES (?, ?, ?)", "__canary_probe", probeVal, t0);
      const row = this.ctx.storage.sql.exec("SELECT v FROM room_kv WHERE k = ?", "__canary_probe").toArray()[0];
      this.ctx.storage.sql.exec("DELETE FROM room_kv WHERE k = ?", "__canary_probe");
      const ok = String(row?.v || "") === probeVal;
      return jsonResp({ ok, doSqliteHealthy: ok, latencyMs: Date.now() - t0, serverTimeMs: Date.now() });
    }
    if (url.pathname.endsWith("/turbo/tts") && request.method === "POST") {
      return this.handleTurboTts(request);
    }
    if (url.pathname.endsWith("/turbo/search") && request.method === "POST") {
      return this.handleTurboSearch(request);
    }
    if (url.pathname.endsWith("/turbo/extract") && request.method === "POST") {
      return this.handleTurboExtract(request);
    }
    if (url.pathname.endsWith("/turbo/ocr-pdf") && request.method === "POST") {
      return this.handleTurboPdfOcr(request);
    }
    if (url.pathname.endsWith("/turbo/alert-email") && request.method === "POST") {
      if (!this.isStrictMasterRoomToken(token) && !verifyHotConfigAdminToken(request, this.env)) {
        return jsonResp({ ok: false, error: "Forbidden: master room token required to send alert email." }, 403);
      }
      const quota = this.checkBurstAndMonthlyCap("alert_email", 30);
      if (!quota.allowed) return jsonResp({ ok: false, reason: quota.reason }, 429);
      let body = {};
      try { body = await request.json(); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
      const res = await sendResendAlertEmail(
        this.env,
        body.subject || "Ultimate Control Center Rig Alert",
        body.message || "Rig alert notification from Ultimate Control Center.",
        body.html || ""
      );
      return jsonResp({ ...res, quota });
    }
    if (url.pathname.endsWith("/livekit-token") && request.method === "POST") {
      const m = url.pathname.match(/\/room\/([A-Za-z0-9_-]{4,48})\/livekit-token$/);
      return this.handleLiveKitToken(request, m ? m[1] : "party");
    }
    if (url.pathname.endsWith("/friend-tokens") && (request.method === "POST" || request.method === "DELETE" || request.method === "GET")) {
      if (!this.isStrictMasterRoomToken(token) && !verifyHotConfigAdminToken(request, this.env)) {
        return jsonResp({ ok: false, error: "Forbidden: only the room master token can manage scoped friend tokens." }, 403);
      }
      const now = Date.now();
      this.ctx.storage.sql.exec("DELETE FROM friend_tokens WHERE expires_at <= ?", now);

      if (request.method === "GET") {
        const rows = this.ctx.storage.sql
          .exec("SELECT token_hash, label, expires_at, created_at FROM friend_tokens ORDER BY created_at DESC LIMIT 50")
          .toArray();
        const tokens = rows.map(r => ({
          tokenHash: String(r.token_hash || ""),
          label: String(r.label || "Friend"),
          friendLabel: String(r.label || "Friend"),
          expires_at: Number(r.expires_at || 0),
          expiresAtMs: Number(r.expires_at || 0),
          created_at: Number(r.created_at || 0),
          createdAtMs: Number(r.created_at || 0)
        }));
        return jsonResp({ ok: true, count: tokens.length, tokens });
      }

      let body = {};
      try { body = await request.json(); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
      const rawTokOrHash = String(body.tokenHash || body.token || "").trim();

      if (request.method === "POST") {
        if (rawTokOrHash.length < 8) {
          return jsonResp({ ok: false, error: "tokenHash (min 8 chars) is required." }, 400);
        }
        const storedHash = /^[a-f0-9]{64}$/i.test(rawTokOrHash)
          ? rawTokOrHash.toLowerCase()
          : await sha256Hex(rawTokOrHash);
        const label = String(body.label || body.friendLabel || "Friend").slice(0, 64);
        const rawExpMs = body.expiresAtMs ? Number(body.expiresAtMs) : (body.expiresAtUnixSec ? Number(body.expiresAtUnixSec) * 1000 : 0);
        const expiresAtMs = Math.max(now + 60_000, rawExpMs || (now + 72 * 3_600_000));
        this.ctx.storage.sql.exec(
          "INSERT OR REPLACE INTO friend_tokens (token_hash, label, expires_at, created_at) VALUES (?, ?, ?, ?)",
          storedHash,
          label,
          expiresAtMs,
          now
        );
        return jsonResp({ ok: true, registered: true, tokenHash: storedHash, label, expiresAtMs });
      }

      if (request.method === "DELETE") {
        if (!rawTokOrHash) {
          return jsonResp({ ok: false, error: "tokenHash is required to revoke friend token." }, 400);
        }
        const hashed = /^[a-f0-9]{64}$/i.test(rawTokOrHash)
          ? rawTokOrHash.toLowerCase()
          : await sha256Hex(rawTokOrHash);
        this.ctx.storage.sql.exec(
          "DELETE FROM friend_tokens WHERE token_hash = ? OR token_hash = ?",
          rawTokOrHash,
          hashed
        );
        return jsonResp({ ok: true, revoked: true });
      }
    }

    if (url.pathname.endsWith("/hot-config") && request.method === "PUT") {
      if (!this.isStrictMasterRoomToken(token) && !verifyHotConfigAdminToken(request, this.env)) {
        return jsonResp({ ok: false, error: "Forbidden: master room token required to update room hot-config." }, 403);
      }
      let body = {};
      try { body = await request.json(); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
      const flagsToStore = (body && typeof body.flags === "object" && body.flags !== null && !Array.isArray(body.flags)) ? body.flags : body;
      this.putKvSafe("hot_config", flagsToStore);
      return jsonResp({ ok: true, saved: true, flags: flagsToStore, serverTimeMs: Date.now() });
    }

    // Private Room Sequential Torrent Swarm Peer Exchange (Zero Public DHT!)
    if (url.pathname.endsWith("/swarm") && (request.method === "POST" || request.method === "GET")) {
      const cutoff = Date.now() - 180_000;
      this.ctx.storage.sql.exec("DELETE FROM swarm_peers WHERE updated_at < ?", cutoff);
      if (request.method === "POST") {
        let body = {};
        try { body = await request.json(); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
        const infoHash = sanitizeId(body.infoHash || "", 64).toLowerCase();
        const peerId = sanitizeId(body.peerId || "peer", 32);
        const endpoints = Array.isArray(body.endpoints) ? body.endpoints.slice(0, 12).map(e => String(e).slice(0, 96)) : [];
        if (!infoHash) return jsonResp({ ok: false, error: "infoHash required" }, 400);
        if (endpoints.length > 0) {
          this.ctx.storage.sql.exec(
            "INSERT OR REPLACE INTO swarm_peers (info_hash, peer_id, endpoints_json, updated_at) VALUES (?, ?, ?, ?)",
            infoHash, peerId, JSON.stringify(endpoints), Date.now()
          );
        }
        if (body.torrentMeta) {
          if (body.torrentMeta.active === false) {
            const active = this.getJsonKv("torrent_state");
            if (!active?.active || !active.offerId || body.torrentMeta.offerId !== active.offerId ||
                infoHash !== active.infoHash || peerId !== active.hostPeerId)
              return jsonResp({ ok: false, error: "Stream offer has changed" }, 409);
            this.ctx.storage.sql.exec("DELETE FROM swarm_peers WHERE info_hash = ? AND peer_id = ?", infoHash, peerId);
          } else if (body.torrentMeta.active === true) {
            body.torrentMeta.infoHash = infoHash;
            body.torrentMeta.hostPeerId = peerId;
          }
          this.putKvSafe("torrent_state", body.torrentMeta);
          this.broadcast({ type: "torrent_sync", state: body.torrentMeta, serverTimeMs: Date.now() });
        }
        const rows = this.ctx.storage.sql
          .exec("SELECT peer_id, endpoints_json, updated_at FROM swarm_peers WHERE info_hash = ?", infoHash)
          .toArray();
        const swarmPeers = rows.map(r => ({
          peerId: String(r.peer_id),
          endpoints: JSON.parse(String(r.endpoints_json || "[]")),
          updatedAt: Number(r.updated_at)
        }));
        return jsonResp({ ok: true, infoHash, peers: swarmPeers, torrentState: this.getJsonKv("torrent_state") });
      } else {
        const activeTorrent = this.getJsonKv("torrent_state");
        const queryHash = sanitizeId(url.searchParams.get("infoHash") || "", 64).toLowerCase();
        const effectiveHash = queryHash || sanitizeId(activeTorrent?.infoHash || "", 64).toLowerCase();
        const rows = effectiveHash
          ? this.ctx.storage.sql.exec("SELECT info_hash, peer_id, endpoints_json, updated_at FROM swarm_peers WHERE info_hash = ?", effectiveHash).toArray()
          : this.ctx.storage.sql.exec("SELECT info_hash, peer_id, endpoints_json, updated_at FROM swarm_peers ORDER BY updated_at DESC LIMIT 32").toArray();
        return jsonResp({
          ok: true,
          infoHash: effectiveHash,
          peers: rows.map(r => ({
            infoHash: String(r.info_hash || effectiveHash),
            peerId: String(r.peer_id),
            endpoints: JSON.parse(String(r.endpoints_json || "[]")),
            updatedAt: Number(r.updated_at || 0)
          })),
          torrentState: activeTorrent
        });
      }
    }

    // 1-Click Encrypted Co-Op Mod / Turkish Patch / Save Pack Relay (/api/pack/<roomId>/<packId>)
    const packMatch = url.pathname.match(/\/pack\/[A-Za-z0-9_-]{4,48}\/([A-Za-z0-9_-]{4,48})$/);
    if (packMatch) {
      const packId = packMatch[1];
      if (request.method === "GET") {
        const metaRows = this.ctx.storage.sql
          .exec("SELECT meta_json, chunk_count, total_bytes, updated_at FROM encrypted_pack_meta WHERE pack_id = ?", packId)
          .toArray();
        if (!metaRows.length) return jsonResp({ ok: false, exists: false, packId, error: "Pack not found or expired." }, 404);
        const chunkRows = this.ctx.storage.sql
          .exec("SELECT cipher_part FROM encrypted_pack_chunks WHERE pack_id = ? ORDER BY chunk_idx ASC", packId)
          .toArray();
        const cipherPayload = chunkRows.map(r => String(r.cipher_part)).join("");
        let meta = {};
        try { meta = JSON.parse(String(metaRows[0].meta_json)); } catch {}
        return jsonResp({
          ok: true,
          exists: true,
          packId,
          meta,
          cipherPayload,
          totalBytes: Number(metaRows[0].total_bytes),
          updatedAt: Number(metaRows[0].updated_at)
        });
      }
      if (request.method === "PUT") {
        const text = await request.text();
        if (text.length > 16_800_000) {
          return jsonResp({ ok: false, error: "Encrypted pack exceeds 16 MB edge relay cap â€” use local .ucc-pack or P2P mode." }, 413);
        }
        let parsed = {};
        try { parsed = JSON.parse(text); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
        const cipherPayload = String(parsed.cipherPayload || "");
        if (!cipherPayload) return jsonResp({ ok: false, error: "cipherPayload is required" }, 400);

        this.pruneOldPacks();
        this.ctx.storage.sql.exec("DELETE FROM encrypted_pack_chunks WHERE pack_id = ?", packId);
        const CHUNK_LEN = 524_288; // 512 KB per SQLite row (well under 2 MB DO SQLite row limit)
        let idx = 0;
        for (let pos = 0; pos < cipherPayload.length; pos += CHUNK_LEN) {
          this.ctx.storage.sql.exec(
            "INSERT INTO encrypted_pack_chunks (pack_id, chunk_idx, cipher_part) VALUES (?, ?, ?)",
            packId,
            idx++,
            cipherPayload.slice(pos, pos + CHUNK_LEN)
          );
        }
        const now = Date.now();
        const metaObj = parsed.meta || {};
        this.ctx.storage.sql.exec(
          "INSERT OR REPLACE INTO encrypted_pack_meta (pack_id, meta_json, chunk_count, total_bytes, updated_at) VALUES (?, ?, ?, ?, ?)",
          packId,
          JSON.stringify(metaObj),
          idx,
          cipherPayload.length,
          now
        );
        this.broadcast({ type: "pack_shared", ok: true, packId, meta: metaObj, updatedAt: now, serverTimeMs: now });
        return jsonResp({ ok: true, packId, chunkCount: idx, bytes: cipherPayload.length, updatedAt: now });
      }
      if (request.method === "DELETE") {
        this.ctx.storage.sql.exec("DELETE FROM encrypted_pack_chunks WHERE pack_id = ?", packId);
        this.ctx.storage.sql.exec("DELETE FROM encrypted_pack_meta WHERE pack_id = ?", packId);
        return jsonResp({ ok: true, deleted: true, packId });
      }
    }

    // List shared encrypted packs in room
    if (url.pathname.endsWith("/packs") && request.method === "GET") {
      const rows = this.ctx.storage.sql
        .exec("SELECT pack_id, meta_json, total_bytes, updated_at FROM encrypted_pack_meta ORDER BY updated_at DESC LIMIT 20")
        .toArray();
      const packs = rows.map(r => {
        let meta = {};
        try { meta = JSON.parse(String(r.meta_json)); } catch {}
        return { packId: String(r.pack_id), meta, totalBytes: Number(r.total_bytes), updatedAt: Number(r.updated_at) };
      });
      return jsonResp({ ok: true, count: packs.length, packs });
    }

    // HTTP State Snapshot (fallback when WebSockets are blocked)
    if (url.pathname.endsWith("/state") && request.method === "GET") {
      return jsonResp({
        ok: true,
        serverTimeMs: Date.now(),
        peers: this.getActivePeers(),
        watchState: this.getJsonKv("watch_state"),
        lobbyState: this.getJsonKv("lobby_state"),
        torrentState: this.getJsonKv("torrent_state")
      });
    }

    // HTTP Event Push (presence / watch_sync / lobby_sync / webrtc_signal)
    if (url.pathname.endsWith("/event") && request.method === "POST") {
      let body = {};
      try { body = await request.json(); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
      const result = this.handleRoomMessage(body, null);
      return jsonResp({ ok: true, serverTimeMs: Date.now(), ...result });
    }

    // End-to-End Client-Encrypted Sync Slots (Co-Op Journal / Taste / Ludusavi Save Index)
    const syncMatch = url.pathname.match(/\/sync\/[A-Za-z0-9_-]{4,48}\/([A-Za-z0-9_-]{1,40})$/);
    if (syncMatch) {
      const slot = syncMatch[1];
      if (request.method === "GET") {
        const rows = this.ctx.storage.sql
          .exec("SELECT slot, cipher_payload, meta_json, updated_at FROM encrypted_sync WHERE slot = ?", slot)
          .toArray();
        if (!rows.length) return jsonResp({ ok: true, exists: false, slot });
        let meta = {};
        try { meta = JSON.parse(String(rows[0].meta_json)); } catch {}
        return jsonResp({
          ok: true,
          exists: true,
          slot,
          cipherPayload: String(rows[0].cipher_payload),
          meta,
          updatedAt: Number(rows[0].updated_at)
        });
      }
      if (request.method === "PUT") {
        const text = await request.text();
        if (text.length > 2_200_000) return jsonResp({ ok: false, error: "Encrypted slot exceeds 2 MB cap." }, 413);
        let parsed = {};
        try { parsed = JSON.parse(text); } catch { return jsonResp({ ok: false, error: "Invalid JSON" }, 400); }
        const cipherPayload = String(parsed.cipherPayload || "");
        if (!cipherPayload) return jsonResp({ ok: false, error: "cipherPayload is required" }, 400);
        const metaJson = JSON.stringify(parsed.meta || {});
        const now = Date.now();
        this.ctx.storage.sql.exec(
          "INSERT OR REPLACE INTO encrypted_sync (slot, cipher_payload, meta_json, updated_at) VALUES (?, ?, ?, ?)",
          slot,
          cipherPayload,
          metaJson,
          now
        );
        this.broadcast({ type: "sync_updated", ok: true, slot, updatedAt: now, serverTimeMs: now });
        return jsonResp({ ok: true, slot, updatedAt: now, bytes: cipherPayload.length });
      }
      if (request.method === "DELETE") {
        this.ctx.storage.sql.exec("DELETE FROM encrypted_sync WHERE slot = ?", slot);
        this.broadcast({ type: "sync_updated", ok: true, slot, deleted: true, updatedAt: Date.now(), serverTimeMs: Date.now() });
        return jsonResp({ ok: true, deleted: true, slot });
      }
    }

    return jsonResp({ ok: false, error: "Unknown room route." }, 404);
  }

  handleRoomMessage(msg, senderWs) {
    const type = String(msg?.type || "");
    const now = Date.now();
    const senderTag = senderWs ? (this.ctx.getTags(senderWs)?.[0] || "") : "";

    if (type === "presence") {
      const peerId = sanitizeId(msg.peerId || senderTag || "peer", 24);
      const nick = String(msg.nickname || "Friend").slice(0, 40);
      const activity = String(msg.activity || "Online").slice(0, 120);
      const fps = Math.max(0, Math.min(999, Number(msg.fps || 0) | 0));
      const gpu = String(msg.gpu || "").slice(0, 60);
      this.ctx.storage.sql.exec(
        "INSERT OR REPLACE INTO peers (peer_id, nickname, activity, fps, gpu, last_seen) VALUES (?, ?, ?, ?, ?, ?)",
        peerId, nick, activity, fps, gpu, now
      );
      const peers = this.getActivePeers();
      this.broadcast({ type: "peers_update", serverTimeMs: now, peers }, senderWs);
      return { peers };
    }

    if (type === "watch_sync") {
      const state = {
        active: !!msg.active,
        title: String(msg.title || "").slice(0, 140),
        domain: String(msg.domain || "film").slice(0, 16),
        isPlaying: !!msg.isPlaying,
        positionSec: Number(msg.positionSec || 0),
        audioTrackId: Number(msg.audioTrackId || 0),
        subTrackId: Number(msg.subTrackId || 0),
        streamMode: String(msg.streamMode || "mpv_sync").slice(0, 24),
        infoHash: String(msg.infoHash || "").slice(0, 64),
        revision: Number(msg.revision || 1),
        updatedBy: String(msg.updatedBy || "Host").slice(0, 40),
        serverTimeMs: now
      };
      this.putKvSafe("watch_state", state);
      this.broadcast({ type: "watch_sync", state, serverTimeMs: now }, senderWs);
      return { watchState: state };
    }

    if (type === "lobby_sync") {
      const lobby = {
        active: !!msg.active,
        game: String(msg.game || msg.gameName || "").slice(0, 120),
        hostNickname: String(msg.hostNickname || "Host").slice(0, 40),
        joinNote: String(msg.joinNote || "").slice(0, 200),
        port: Number(msg.port || 0) | 0,
        hostIp: String(msg.hostIp || "").slice(0, 80),
        serverTimeMs: now
      };
      this.putKvSafe("lobby_state", lobby);
      this.broadcast({ type: "lobby_sync", ok: true, lobby, lobbyState: lobby, serverTimeMs: now }, senderWs);
      return { ok: true, lobbyState: lobby };
    }

    if (type === "webrtc_signal") {
      const out = {
        type: "webrtc_signal",
        signalType: String(msg.signalType || "").slice(0, 32), // offer | answer | ice | stream_ready | stream_ended
        fromPeerId: sanitizeId(msg.fromPeerId || senderTag || "peer", 24),
        fromNickname: String(msg.fromNickname || "Friend").slice(0, 40),
        targetPeerId: sanitizeId(msg.targetPeerId || "", 24),
        sdpOrCandidate: msg.sdpOrCandidate || null,
        mediaKind: String(msg.mediaKind || "watch_and_voice").slice(0, 32),
        serverTimeMs: now
      };
      const delivered = this.sendToPeer(out.targetPeerId, out, senderWs);
      return { delivered };
    }

    if (type === "voice_state") {
      const muted = !!(msg.micMuted ?? msg.muted);
      const out = {
        type: "voice_state",
        ok: true,
        peerId: sanitizeId(msg.peerId || senderTag || "peer", 24),
        nickname: String(msg.nickname || "Friend").slice(0, 40),
        active: msg.active !== undefined ? !!msg.active : true,
        micMuted: muted,
        muted,
        topology: String(msg.topology || "p2p_turn").slice(0, 40),
        sharingScreen: !!msg.sharingScreen,
        serverTimeMs: now
      };
      this.broadcast(out, senderWs);
      return { ok: true, broadcast: true, voiceState: out };
    }

    if (type === "torrent_sync") {
      const tState = {
        active: !!msg.active,
        title: String(msg.title || "").slice(0, 140),
        infoHash: sanitizeId(msg.infoHash || "", 64).toLowerCase(),
        magnetUri: String(msg.magnetUri || "").slice(0, 2048),
        torrentB64: String(msg.torrentB64 || "").slice(0, 260_000),
        tmetaPackId: sanitizeId(msg.tmetaPackId || "", 48),
        fileSizeBytes: Number(msg.fileSizeBytes || 0),
        hostNickname: String(msg.hostNickname || "Host").slice(0, 40),
        serverTimeMs: now
      };
      this.putKvSafe("torrent_state", tState);
      this.broadcast({ type: "torrent_sync", state: tState, serverTimeMs: now }, senderWs);
      return { torrentState: tState };
    }

    if (type === "ping") {
      if (senderWs) {
        try { senderWs.send(JSON.stringify({ type: "pong", serverTimeMs: now })); } catch {}
      }
      return { pong: true };
    }

    return {};
  }

  async webSocketMessage(ws, message) {
    try {
      const parsed = JSON.parse(typeof message === "string" ? message : new TextDecoder().decode(message));
      this.handleRoomMessage(parsed, ws);
    } catch {}
  }

  async webSocketClose(ws) {
    const tags = this.ctx.getTags(ws);
    if (tags && tags.length > 0) {
      this.ctx.storage.sql.exec("DELETE FROM peers WHERE peer_id = ?", tags[0]);
      this.broadcast({ type: "peers_update", serverTimeMs: Date.now(), peers: this.getActivePeers() }, ws);
    }
  }
}

const PORTAL_HTML = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>Ultimate Control Center â€” Friend Portal & Multi-Domain Cloud Relay</title>
<style>
  :root { color-scheme: dark; }
  body { margin:0; font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif; background: radial-gradient(circle at top, #131b2e 0%, #090d16 68%); color:#e6eefc; min-height:100vh; display:flex; align-items:center; justify-content:center; padding:24px; }
  .card { max-width:790px; width:100%; background:rgba(18,24,40,.9); border:1px solid rgba(56,189,248,.28); border-radius:18px; padding:28px; box-shadow:0 24px 70px rgba(0,0,0,.55); }
  .badge { display:inline-block; padding:4px 10px; border-radius:999px; font-size:12px; font-weight:700; background:rgba(16,185,129,.18); color:#6ee7b7; border:1px solid rgba(16,185,129,.35); }
  h1 { margin:12px 0 6px; font-size:26px; letter-spacing:-.02em; }
  p { color:#a8b6d0; line-height:1.55; margin:0 0 14px; }
  .grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(225px,1fr)); gap:12px; margin:18px 0; }
  .tile { background:rgba(255,255,255,.04); border:1px solid rgba(255,255,255,.09); border-radius:12px; padding:14px; }
  .tile h3 { margin:0 0 6px; font-size:14px; color:#38bdf8; }
  .tile p { font-size:13px; margin:0; }
  code { background:rgba(56,189,248,.12); color:#7dd3fc; padding:2px 6px; border-radius:6px; font-size:12.5px; }
  .foot { margin-top:16px; font-size:12px; color:#7c8ca8; display:flex; justify-content:space-between; flex-wrap:wrap; gap:8px; }
</style>
</head>
<body>
  <main class="card">
    <span class="badge">${RELEASE_META.tag} â€¢ Multi-Domain Zero-Tailscale Edge Relay Online</span>
    <h1>Ultimate Control Center â€” Friend Portal</h1>
    <p>Primary Edge: <code>ucc.zuhal.dev</code> &nbsp;â€¢&nbsp; Secondary Failover: <code>ucc.zuhalkaradavut.me</code> &nbsp;â€¢&nbsp; 100% Local LAN / Tailscale P2P Fallback.</p>
    <div class="grid">
      <div class="tile"><h3>1. Verify the ZIP</h3><p>Check the SHA-256 checksum from GitHub Releases before extracting the archive.</p></div>
      <div class="tile"><h3>2. Dual-Mode CGNAT Watch Party</h3><p>Stream 60 FPS WebRTC Video + Party Voice over <code>STUN / TURN TLS 443</code>, or stream Sequential Private <code>MonoTorrent</code> pieces straight into <code>mpv</code> (&lt;40 ms sync).</p></div>
      <div class="tile"><h3>3. 1-Click Co-Op &amp; Turkish Packs</h3><p>Paste any <code>ucc-pack://</code> link inside <strong>Friends &amp; Party</strong> to auto-backup &amp; install Co-Op mods, Turkish patches, or saves with 1-click rollback.</p></div>
    </div>
    <p>Health API: <code>GET /api/health</code> &nbsp;â€¢&nbsp; Release Feed: <code>GET /api/release/latest</code> &nbsp;â€¢&nbsp; E2E AES-256-GCM Encrypted.</p>
    <div class="foot"><span>Cloudflare Workers + SQLite Durable Objects</span><span>All features toggleable with 100% local fallbacks</span></div>
  </main>
</body>
</html>`;

function redactRelayUrl(rawUrl) {
  try {
    const u = new URL(rawUrl);
    for (const k of [...u.searchParams.keys()]) {
      if (/token|key|secret|auth|pin|pass/i.test(k)) u.searchParams.set(k, "[REDACTED]");
    }
    return u.toString();
  } catch {
    return "https://ucc.zuhal.dev/[redacted]";
  }
}

async function reportEdgeFaultSafe(err, request, env) {
  try {
    const msg = String(err?.message || err || "Unknown Worker error").slice(0, 500);
    const stack = String(err?.stack || "").slice(0, 3000);
    const cleanUrl = redactRelayUrl(request?.url || "");
    const tasks = [];

    if (env?.HONEYBADGER_API_KEY) {
      tasks.push(fetch("https://api.honeybadger.io/v1/notices", {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "X-API-Key": env.HONEYBADGER_API_KEY,
          "Accept": "application/json"
        },
        body: JSON.stringify({
          notifier: { name: "ucc-party-relay-worker", url: "https://ucc.zuhal.dev", version: RELEASE_META.version },
          error: { class: err?.name || "WorkerError", message: msg },
          request: { url: cleanUrl, component: "worker", action: request?.method || "GET" },
          server: { environment_name: "production", project_root: "/cloud-relay" }
        })
      }).catch(() => {}));
    }

    if (env?.SENTRY_DSN) {
      const m = String(env.SENTRY_DSN).match(/^(https?):\/\/([^@]+)@([^/]+)\/(\d+)$/);
      if (m) {
        const [, proto, pubKey, host, projectId] = m;
        const endpoint = `${proto}://${host}/api/${projectId}/store/?sentry_version=7&sentry_key=${encodeURIComponent(pubKey)}`;
        tasks.push(fetch(endpoint, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            release: `ucc-party-relay@${RELEASE_META.version}`,
            environment: "production",
            level: "error",
            platform: "javascript",
            message: msg,
            request: { url: cleanUrl, method: request?.method || "GET" },
            extra: { stack }
          })
        }).catch(() => {}));
      }
    }

    if (tasks.length) await Promise.allSettled(tasks);
  } catch {}
}

async function runSyntheticEdgeCanary(env) {
  const startedAt = Date.now();
  const checks = {
    doSqliteRoundtrip: false,
    doLatencyMs: -1,
    releaseMetadataValid: Boolean(RELEASE_META.version && /^[a-f0-9]{64}$/i.test(RELEASE_META.sha256 || "")),
    releaseDistributionConfigured: Boolean(env.RELEASE_BUCKET || env.GITHUB_RELEASE_TOKEN ||
      RELEASE_META.downloadUrl === 'https://github.com/nubabanu/UltimateControlCenter-Public/releases/download/' +
        RELEASE_META.tag + '/UltimateControlCenter-' + RELEASE_META.tag + '-Clean-Friend-Portable.zip'),
    r2BucketBound: Boolean(env.RELEASE_BUCKET),
    r2ObjectHealthy: null,
    turboChatReady: Boolean(env.CEREBRAS_API_KEY || env.GROQ_API_KEY || env.SAMBANOVA_API_KEY || env.MISTRAL_API_KEY || env.COHERE_API_KEY || env.OPENROUTER_API_KEY || env.AI),
    turboVoiceReady: Boolean(env.DEEPGRAM_API_KEY || env.CARTESIA_API_KEY || env.ELEVENLABS_API_KEY || env.AI),
    turboDemucsReady: Boolean(env.MODAL_DEMUCS_URL || env.HF_TOKEN),
    turnNatReady: Boolean((env.CF_TURN_KEY_ID && env.CF_TURN_API_TOKEN) || env.LIVEKIT_URL)
  };

  try {
    const ns = env.PARTY_ROOMS || env.PARTY_ROOM;
    if (ns) {
      const stub = getRoomStub(ns, "ucc_canary_probe");
      const resp = await stub.fetch(new Request("https://ucc.zuhal.dev/api/room/ucc_canary_probe/canary-ping", {
        method: "POST",
        headers: { "X-Internal-Canary": "1" }
      }));
      if (resp.ok) {
        const j = await resp.json();
        checks.doSqliteRoundtrip = Boolean(j?.doSqliteHealthy);
        checks.doLatencyMs = Number(j?.latencyMs ?? 0);
      }
    }
  } catch {}

  if (env.RELEASE_BUCKET && typeof env.RELEASE_BUCKET.head === "function") {
    try {
      const expectedZip = `UltimateControlCenter-${RELEASE_META.tag}-Clean-Friend-Portable.zip`;
      const headObj = (await env.RELEASE_BUCKET.head(expectedZip)) || (await env.RELEASE_BUCKET.head("UltimateControlCenter-latest.zip"));
      checks.r2ObjectHealthy = Boolean(headObj && Number(headObj.size || 0) > 10_000_000);
    } catch {
      checks.r2ObjectHealthy = false;
    }
  }

  const ok = checks.doSqliteRoundtrip && checks.releaseMetadataValid && checks.releaseDistributionConfigured && checks.turboChatReady;
  return {
    ok,
    service: "ucc-party-relay",
    version: RELEASE_META.version,
    totalLatencyMs: Date.now() - startedAt,
    checkedAtUtc: new Date().toISOString(),
    checks
  };
}

export default {
  async fetch(request, env, ctx) {
    try {
      return await this._handleFetch(request, env, ctx);
    } catch (err) {
      if (ctx && typeof ctx.waitUntil === "function") {
        ctx.waitUntil(reportEdgeFaultSafe(err, request, env));
      } else {
        await reportEdgeFaultSafe(err, request, env);
      }
      return jsonResp({ ok: false, error: "Internal relay error", code: "EDGE_FAULT" }, 500);
    }
  },

  async scheduled(controller, env, ctx) {
    const res = await runSyntheticEdgeCanary(env);
    if (!res.ok) {
      const msg = `UCC Edge Scheduled Canary degraded: ${JSON.stringify(res.checks)}`;
      const work = Promise.allSettled([
        sendResendAlertEmail(env, "[UCC Alert] Edge Relay Scheduled Canary Degraded", msg),
        reportEdgeFaultSafe(new Error(msg), new Request("https://ucc.zuhal.dev/api/canary"), env)
      ]);
      if (ctx && typeof ctx.waitUntil === "function") ctx.waitUntil(work);
      else await work;
    }
  },

  async _handleFetch(request, env, ctx = null) {
    if (request.method === "OPTIONS") return jsonResp({ ok: true });
    const url = new URL(request.url);

    if (url.pathname === "/" || url.pathname === "/portal") {
      return new Response(PORTAL_HTML, {
        headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "public, max-age=120" }
      });
    }

    if (url.pathname === "/api/health") {
      return jsonResp({
        ok: true,
        service: "ucc-party-relay",
        version: RELEASE_META.version,
        host: url.hostname,
        primaryDomain: RELEASE_META.primaryDomain,
        secondaryDomain: RELEASE_META.secondaryDomain,
        transport: "cloudflare-durable-object-sqlite",
        features: {
          webrtcSignaling: true,
          privateSwarmExchange: true,
          encryptedPacks: true,
          turboChatConfigured: Boolean(env.CEREBRAS_API_KEY || env.GROQ_API_KEY || env.SAMBANOVA_API_KEY || env.MISTRAL_API_KEY || env.FIREWORKS_API_KEY || env.COHERE_API_KEY || env.OPENROUTER_API_KEY || env.AI),
          turboChatProvider: env.CEREBRAS_API_KEY ? "cerebras" : (env.GROQ_API_KEY ? "groq" : (env.SAMBANOVA_API_KEY ? "sambanova" : (env.MISTRAL_API_KEY ? "mistral" : (env.FIREWORKS_API_KEY ? "fireworks" : (env.COHERE_API_KEY ? "cohere" : (env.OPENROUTER_API_KEY ? "openrouter" : (env.AI ? "cloudflare-llama-3.3-70b-fp8-fast" : "none"))))))),
          turboSttConfigured: Boolean(env.DEEPGRAM_API_KEY || env.AI),
          turboSttProvider: env.DEEPGRAM_API_KEY ? "deepgram-nova-3" : (env.AI ? "cloudflare-whisper-large-v3-turbo" : "none"),
          turboTtsConfigured: Boolean(env.CARTESIA_API_KEY || env.ELEVENLABS_API_KEY || env.DEEPGRAM_API_KEY),
          turboTtsProvider: env.CARTESIA_API_KEY ? "cartesia-sonic-2" : (env.ELEVENLABS_API_KEY ? "elevenlabs-flash-v2.5" : (env.DEEPGRAM_API_KEY ? "deepgram-aura-2" : "local-neural-or-sapi")),
          turboSearchConfigured: true,
          turboSearchProvider: env.SERPER_API_KEY ? "serper" : (env.BRAVE_API_KEY ? "brave" : (env.TAVILY_API_KEY ? "tavily" : (env.EXA_API_KEY ? "exa" : "cloudflare-edge-zero-key"))),
          turboExtractConfigured: true,
          turboExtractProvider: env.FIRECRAWL_API_KEY ? "firecrawl" : (env.TAVILY_API_KEY ? "tavily" : (env.EXA_API_KEY ? "exa" : (env.ANCHOR_API_KEY ? "anchor-browser" : "cloudflare-edge-zero-key-reader"))),
          turboVisionConfigured: Boolean(env.GROQ_API_KEY || env.MISTRAL_API_KEY || env.SAMBANOVA_API_KEY || env.FIREWORKS_API_KEY || env.OPENROUTER_API_KEY || env.AI),
          turboVisionProvider: env.GROQ_API_KEY ? "groq-llama-4-scout-vision" : (env.MISTRAL_API_KEY ? "mistral-pixtral-12b" : (env.SAMBANOVA_API_KEY ? "sambanova-llama-4-maverick" : (env.AI ? "cloudflare-llama-3.2-11b-vision" : "none"))),
          turboSrtConfigured: Boolean(env.MODAL_SRT_URL || env.GROQ_API_KEY || env.AI),
          turboSrtProvider: env.MODAL_SRT_URL ? "modal-gpu-whisper-large-v3-turbo" : (env.GROQ_API_KEY ? "groq-whisper-large-v3-turbo" : (env.AI ? "cloudflare-whisper-large-v3-turbo" : "none")),
          turboDemucsConfigured: Boolean(env.MODAL_DEMUCS_URL || env.HF_TOKEN),
          turboDemucsProvider: env.MODAL_DEMUCS_URL ? "modal-gpu-htdemucs" : (env.HF_TOKEN ? "hf-zerogpu-uvr-mdx-hq3" : "zero-gpu-public"),
          turboTranslateConfigured: true,
          edgeReleaseCacheEnabled: true,
          r2ReleaseBucketBound: Boolean(env.RELEASE_BUCKET),
          llamaParseOcrConfigured: Boolean(env.LLAMA_CLOUD_API_KEY),
          anchorBrowserConfigured: Boolean(env.ANCHOR_API_KEY),
          resendAlertsConfigured: Boolean(env.RESEND_API_KEY),
          privateReleaseStreamConfigured: Boolean(env.RELEASE_BUCKET || env.GITHUB_RELEASE_TOKEN),
          livekitSfuConfigured: Boolean(env.LIVEKIT_URL && env.LIVEKIT_API_KEY && env.LIVEKIT_API_SECRET),
          unkeyAuthConfigured: Boolean(env.UNKEY_ROOT_KEY),
          hotConfigEnabled: true,
          hotConfigAdminProtected: Boolean(env.HOT_CONFIG_ADMIN_TOKEN),
          cerebrasChatConfigured: Boolean(env.CEREBRAS_API_KEY),
          groqChatConfigured: Boolean(env.GROQ_API_KEY),
          sambanovaChatConfigured: Boolean(env.SAMBANOVA_API_KEY),
          mistralChatConfigured: Boolean(env.MISTRAL_API_KEY),
          fireworksChatConfigured: Boolean(env.FIREWORKS_API_KEY),
          cohereChatConfigured: Boolean(env.COHERE_API_KEY),
          openrouterChatConfigured: Boolean(env.OPENROUTER_API_KEY),
          deepgramSttConfigured: Boolean(env.DEEPGRAM_API_KEY),
          cartesiaTtsConfigured: Boolean(env.CARTESIA_API_KEY),
          elevenlabsTtsConfigured: Boolean(env.ELEVENLABS_API_KEY),
          serperSearchConfigured: Boolean(env.SERPER_API_KEY),
          braveSearchConfigured: Boolean(env.BRAVE_API_KEY),
          tavilyConfigured: Boolean(env.TAVILY_API_KEY),
          firecrawlConfigured: Boolean(env.FIRECRAWL_API_KEY),
          exaConfigured: Boolean(env.EXA_API_KEY),
          workersAiConfigured: Boolean(env.AI),
          turnTls443Configured: Boolean((env.CF_TURN_KEY_ID && env.CF_TURN_API_TOKEN) || env.LIVEKIT_TURN_URL || env.TURN_URLS)
        },
        serverTimeMs: Date.now()
      });
    }

    if (url.pathname === "/api/hot-config") {
      if (request.method === "PUT") {
        if (!verifyHotConfigAdminToken(request, env)) {
          return jsonResp({ ok: false, error: "Forbidden: valid HOT_CONFIG_ADMIN_TOKEN is required to modify global hot-config." }, 403);
        }
      } else if (request.method !== "GET") {
        return jsonResp({ ok: false, error: "Method not allowed" }, 405);
      }
      const ns = env.PARTY_ROOMS || env.PARTY_ROOM;
      return getRoomStub(ns, "global_hot_config").fetch(new Request(new URL("/api/room/global_hot_config/hot-config", url.origin), request));
    }

    if (url.pathname === "/api/canary") {
      const canary = await runSyntheticEdgeCanary(env);
      return jsonResp(canary, canary.ok ? 200 : 503);
    }

    if (url.pathname === "/api/release/latest") {
      return jsonResp(RELEASE_META);
    }

    if ((url.pathname === "/api/release/download" || /^\/api\/room\/[A-Za-z0-9_-]{4,48}\/release\/download$/i.test(url.pathname)) && request.method === "GET") {
      return handlePrivateReleaseDownload(request, env, ctx);
    }

    // Room WebSocket: /ws/<roomId>
    const wsMatch = url.pathname.match(/^\/ws\/([A-Za-z0-9_-]{4,48})$/);
    if (wsMatch) {
      if (wsMatch[1].toLowerCase() === "global_hot_config") {
        return jsonResp({ ok: false, error: "Forbidden room name." }, 403);
      }
      const ns = env.PARTY_ROOMS || env.PARTY_ROOM;
      const stub = getRoomStub(ns, wsMatch[1]);
      return stub.fetch(request);
    }

    // Room HTTP state/event/sync/pack/turbo/swarm/ice-config:
    // /api/room/<roomId>/... | /api/sync/<roomId>/<slot> | /api/pack/<roomId>/<packId>
    const roomMatch = url.pathname.match(/^\/api\/(?:room|sync|pack)\/([A-Za-z0-9_-]{4,48})(\/.*)?$/);
    if (roomMatch) {
      const ns = env.PARTY_ROOMS || env.PARTY_ROOM;
      const stub = getRoomStub(ns, roomMatch[1]);
      return stub.fetch(request);
    }

    return jsonResp({ ok: false, error: "Not found" }, 404);
  }
};
