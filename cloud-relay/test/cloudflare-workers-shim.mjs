import { DatabaseSync } from 'node:sqlite';

export class DurableObject {
  constructor(ctx, env) {
    this.ctx = ctx;
    this.env = env;
  }
}

export function createMockDurableObjectNamespace(DOClass, env) {
  const instances = new Map();

  function getOrCreate(name) {
    if (instances.has(name)) return instances.get(name);
    const db = new DatabaseSync(':memory:');
    const kv = new Map();
    const websockets = [];
    const blockPromises = [];

    const sql = {
      exec(query, ...params) {
        const trimmed = String(query || '').trim();
        if (params.length === 0 && trimmed.includes(';') && /^(CREATE|PRAGMA|BEGIN|COMMIT)/i.test(trimmed)) {
          db.exec(trimmed);
          return { toArray: () => [], one: () => null };
        }
        const stmt = db.prepare(trimmed);
        if (/^\s*(SELECT|PRAGMA)/i.test(trimmed)) {
          const rows = stmt.all(...params);
          return {
            toArray: () => rows,
            one: () => rows[0] ?? null,
            [Symbol.iterator]: () => rows[Symbol.iterator]()
          };
        }
        stmt.run(...params);
        return {
          toArray: () => [],
          one: () => null,
          [Symbol.iterator]: () => [][Symbol.iterator]()
        };
      }
    };

    const ctx = {
      id: { toString: () => name, name },
      storage: {
        sql,
        async get(k) { return kv.get(k); },
        async put(k, v) { kv.set(k, v); },
        async delete(k) { kv.delete(k); }
      },
      blockConcurrencyWhile(fn) {
        const p = Promise.resolve().then(() => fn());
        blockPromises.push(p);
        return p;
      },
      getWebSockets() { return websockets; },
      acceptWebSocket(ws) { websockets.push(ws); },
      waitUntil(p) { Promise.resolve(p).catch(() => {}); }
    };

    const inst = new DOClass(ctx, env);
    const stub = {
      async fetch(req) {
        if (blockPromises.length) await Promise.all(blockPromises);
        return inst.fetch(req instanceof Request ? req : new Request(req));
      }
    };
    instances.set(name, stub);
    return stub;
  }

  return {
    idFromName(name) { return name; },
    get(id) { return getOrCreate(String(id)); },
    getByName(name) { return getOrCreate(String(name)); }
  };
}
