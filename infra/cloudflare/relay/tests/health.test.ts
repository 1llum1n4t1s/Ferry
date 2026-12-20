import { describe, expect, it, vi } from 'vitest';
import worker from '../src/index';
import type { Env } from '../src/index';

function healthyEnv() {
  const prepare = vi.fn();
  const kvGet = vi.fn();
  const env = {
    SESSION_HMAC_SECRET: 'test-secret',
    SALT: 'test-salt',
    PAIR_LEDGER_MODE: 'transition',
    DB: { prepare },
    DEVICE_KEY_BINDING: { get: kvGet },
  } as unknown as Env;
  return { env, prepare, kvGet };
}

describe('/health', () => {
  it('設定/binding readiness を確認するが公開リクエストごとに D1/KV を呼ばない', async () => {
    const { env, prepare, kvGet } = healthyEnv();
    const response = await worker.fetch(
      new Request('https://relay.test/health'),
      env,
      {} as ExecutionContext,
    );

    expect(response.status).toBe(200);
    expect(prepare).not.toHaveBeenCalled();
    expect(kvGet).not.toHaveBeenCalled();
  });

  it('撤去済みの /ferry-relay は 404 を返す', async () => {
    const { env } = healthyEnv();
    const response = await worker.fetch(
      new Request('https://relay.test/ferry-relay?pairId=x&role=offer', { headers: { Upgrade: 'websocket' } }),
      env,
      {} as ExecutionContext,
    );

    expect(response.status).toBe(404);
  });

  it('PAIR_LEDGER_MODE が不正なら 503 で failed に載せる', async () => {
    const { env } = healthyEnv();
    const response = await worker.fetch(
      new Request('https://relay.test/health'),
      { ...env, PAIR_LEDGER_MODE: 'typo' } as unknown as Env,
      {} as ExecutionContext,
    );

    expect(response.status).toBe(503);
    expect(await response.json()).toEqual({ ok: false, failed: ['PAIR_LEDGER_MODE'] });
  });
});
