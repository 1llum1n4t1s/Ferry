import { describe, it, expect, vi } from 'vitest';
import { pairLedgerDb } from './d1-fixture';
import { handlePresence } from '../src/device-routes';
import { mintSessionToken } from '../src/auth';
import type { Env } from '../src/index';

const A = 'a'.repeat(32);
const B = 'b'.repeat(32);
const SECRET = 'test-cf-hmac-secret-0123456789';

function makeEnv(db: D1Database, fetch = vi.fn(async () => new Response(JSON.stringify({ ok: true }), { status: 200 }))): Env {
  return {
    DB: db,
    SALT: 'test-salt',
    SESSION_HMAC_SECRET: SECRET,
    DEVICE: {
      idFromName: vi.fn(() => ({ id: 'device' })),
      get: vi.fn(() => ({ fetch })),
    },
  } as unknown as Env;
}

async function presenceRequest(env: Env, method: string, path: string): Promise<Response> {
  const token = await mintSessionToken(A, 3600, env);
  const url = new URL(`https://relay.test${path}`);
  return handlePresence(
    new Request(url, { method, headers: { Authorization: `Bearer ${token}` } }),
    env,
    url,
  );
}

describe('peer presence の正式 pair 台帳 gate', () => {
  it('required では未登録 peer の GET を拒否し DeviceDO を起こさない', async () => {
    const fetch = vi.fn(async () => new Response(JSON.stringify({ ok: true }), { status: 200 }));
    const env = { ...makeEnv(pairLedgerDb(null), fetch), PAIR_LEDGER_MODE: 'required' } as unknown as Env;

    const res = await presenceRequest(env, 'GET', `/presence/${B}`);

    expect(res.status).toBe(403);
    expect(((await res.json()) as { error: string }).error).toBe('NOT_PAIRED');
    expect(fetch).not.toHaveBeenCalled();
  });

  it('registered peer の GET は DeviceDO へ forward する', async () => {
    const fetch = vi.fn(async () => new Response(JSON.stringify({ lastSeen: 1 }), { status: 200 }));
    const env = { ...makeEnv(pairLedgerDb({ pair_id: `${A}_${B}` }), fetch), PAIR_LEDGER_MODE: 'required' } as unknown as Env;

    const res = await presenceRequest(env, 'GET', `/presence/${B}/last-seen`);

    expect(res.status).toBe(200);
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  it('D1 例外は 503 で fail closed にし、DeviceDO を起こさない', async () => {
    const fetch = vi.fn(async () => new Response(null, { status: 200 }));
    const env = { ...makeEnv(pairLedgerDb(new Error('D1 down')), fetch), PAIR_LEDGER_MODE: 'required' } as unknown as Env;

    const res = await presenceRequest(env, 'GET', `/presence/${B}`);

    expect(res.status).toBe(503);
    expect(fetch).not.toHaveBeenCalled();
  });

  it('transition では未登録 peer / DB binding 無しを互換許可し、ログ文言を維持する。D1 例外は 503 とログ', async () => {
    const logSpy = vi.spyOn(console, 'log').mockImplementation(() => {});
    const errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    try {
      const unregistered = makeEnv(pairLedgerDb(null));
      expect((await presenceRequest(unregistered, 'GET', `/presence/${B}`)).status).toBe(200);
      expect(logSpy).toHaveBeenCalledWith('presence unregistered pair; legacy transition allowed', '{"mode":"transition"}');

      const noDb = { ...makeEnv(pairLedgerDb(null)), DB: undefined } as unknown as Env;
      expect((await presenceRequest(noDb, 'GET', `/presence/${B}`)).status).toBe(200);
      expect(logSpy).toHaveBeenCalledWith('presence pair ledger unavailable; legacy transition allowed', '{"mode":"transition"}');

      const broken = makeEnv(pairLedgerDb(new Error('D1 down')));
      expect((await presenceRequest(broken, 'GET', `/presence/${B}`)).status).toBe(503);
      expect(errorSpy).toHaveBeenCalledWith('presence pair ledger D1 failed', 'Error: D1 down');
    } finally {
      logSpy.mockRestore();
      errorSpy.mockRestore();
    }
  });

  it('明示された不正な PAIR_LEDGER_MODE は transition に降格せず 503', async () => {
    const fetch = vi.fn(async () => new Response(null, { status: 200 }));
    const env = { ...makeEnv(pairLedgerDb(null), fetch), PAIR_LEDGER_MODE: 'typo' } as unknown as Env;

    const res = await presenceRequest(env, 'GET', `/presence/${B}`);

    expect(res.status).toBe(503);
    expect(((await res.json()) as { error: string }).error).toBe('PAIR_LEDGER_MISCONFIGURED');
    expect(fetch).not.toHaveBeenCalled();
  });

  it('self の GET/POST/DELETE は台帳 gate を受けず従来契約を維持する', async () => {
    const fetch = vi.fn(async () => new Response(JSON.stringify({ ok: true }), { status: 200 }));
    const env = { ...makeEnv(pairLedgerDb(new Error('D1 down')), fetch), PAIR_LEDGER_MODE: 'required' } as unknown as Env;
    const token = await mintSessionToken(A, 3600, env);
    const url = new URL(`https://relay.test/presence/${A}`);

    const get = await handlePresence(new Request(url, { method: 'GET', headers: { Authorization: `Bearer ${token}` } }), env, url);
    const post = await handlePresence(new Request(url, { method: 'POST', headers: { Authorization: `Bearer ${token}`, 'content-type': 'application/json' }, body: '{}' }), env, url);
    const del = await handlePresence(new Request(url, { method: 'DELETE', headers: { Authorization: `Bearer ${token}` } }), env, url);

    expect(get.status).toBe(200);
    expect(post.status).toBe(200);
    expect(del.status).toBe(200);
    expect(fetch).toHaveBeenCalledTimes(3);
  });

  it('self presence の 64KiB 超過本文は DeviceDO を起こす前に 413', async () => {
    const fetch = vi.fn(async () => new Response(null, { status: 200 }));
    const env = makeEnv(pairLedgerDb(null), fetch);
    const token = await mintSessionToken(A, 3600, env);
    const url = new URL(`https://relay.test/presence/${A}`);
    const res = await handlePresence(new Request(url, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}`, 'content-type': 'application/json' },
      body: 'x'.repeat(64 * 1024 + 1),
    }), env, url);

    expect(res.status).toBe(413);
    expect(((await res.json()) as { error: string }).error).toBe('BODY_TOO_LARGE');
    expect(env.DEVICE.idFromName).not.toHaveBeenCalled();
    expect(fetch).not.toHaveBeenCalled();
  });
});
