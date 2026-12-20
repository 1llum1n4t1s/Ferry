/**
 * Ferry バックエンド (Cloudflare Workers + Durable Objects)
 *
 * シグナリング (/sig)、ペアリング (/pair /pairs)、inbox WebSocket・presence、/auth、/health を提供する。
 * WebSocket リレー転送 (/ferry-relay) は撤去済みで、データ転送は端末間の直接接続だけで行う。
 */

import { cleanupExpiredPairingData } from './maintenance';
import { drainPairingOutbox } from './pairing-outbox';

export interface Env {
  /** signaling DO (PairDO)。pairId-keyed で offers/answers/endpoints/probes を保持する。 */
  PAIR: DurableObjectNamespace;
  /** device DO (DeviceDO)。deviceId-keyed で presence + pairing inbox(WS) を保持する。 */
  DEVICE: DurableObjectNamespace;
  /** ペア台帳 D1 (sessions/pairing_nonces/pairs)。 */
  DB: D1Database;
  /** pairId ハッシュ化用ソルト。 */
  SALT: string;

  // === device 鍵バインディング (auth.ts) ===
  DEVICE_KEY_BINDING: KVNamespace;
  SESSION_HMAC_SECRET: string;

  // === rate limit bindings ===
  RATELIMIT_IP?: RateLimit;
  RATELIMIT_DEVICE?: RateLimit;
  RATELIMIT_SESSION?: RateLimit;
  RATELIMIT_SIG?: RateLimit;

  /** ペア台帳が未登録の認証接続を legacy へ縮退させる移行モード。 */
  PAIR_LEDGER_MODE?: string;
}

// RateLimit / RateLimitOptions は @cloudflare/workers-types が提供する。

// CF 単独完結移行: DO クラスを entry module から re-export (Workers の DO クラス公開要件)。
export { PairDO } from './pairdo';
export { DeviceDO } from './devicedo';

const worker = {
  async fetch(req: Request, env: Env, ctx: ExecutionContext): Promise<Response> {
    const url = new URL(req.url);

    if (url.pathname === '/health') {
      const failed: string[] = [];
      if (!env.SESSION_HMAC_SECRET) failed.push('SESSION_HMAC_SECRET');
      if (!env.SALT) failed.push('SALT');
      if (!resolveLedgerMode(env.PAIR_LEDGER_MODE)) failed.push('PAIR_LEDGER_MODE');
      // 公開 health を D1/KV の従量 subrequest 増幅器にしない。binding と設定の
      // readiness だけを同期確認し、実アクセス障害は各 route が fail closed で返す。
      if (!env.DB || typeof env.DB.prepare !== 'function') failed.push('D1');
      if (!env.DEVICE_KEY_BINDING || typeof env.DEVICE_KEY_BINDING.get !== 'function') failed.push('KV');
      if (failed.length > 0) {
        console.error('health: degraded', JSON.stringify({ failed }));
        return jsonResponse(503, { ok: false, failed });
      }
      return new Response('OK', { status: 200 });
    }

    if (url.pathname === '/auth/token') {
      if (req.method === 'POST') {
        const { handleAuthToken } = await import('./auth');
        return handleAuthToken(req, env);
      }
      return new Response('Method Not Allowed', { status: 405, headers: { allow: 'POST' } });
    }

    if (url.pathname.startsWith('/sig/')) {
      const { handleSignaling } = await import('./signaling-routes');
      return handleSignaling(req, env, url, ctx);
    }

    if (url.pathname === '/inbox') {
      const { handleInbox } = await import('./device-routes');
      return handleInbox(req, env);
    }
    if (url.pathname.startsWith('/presence/')) {
      const { handlePresence } = await import('./device-routes');
      return handlePresence(req, env, url);
    }

    if (url.pathname === '/pair/create') {
      if (req.method === 'POST') {
        const { handlePairCreate } = await import('./pairing-routes');
        return handlePairCreate(req, env);
      }
      return new Response('Method Not Allowed', { status: 405, headers: { allow: 'POST' } });
    }
    if (url.pathname.startsWith('/pair/session')) {
      const { handlePairSession } = await import('./pairing-routes');
      return handlePairSession(req, env, url);
    }
    if (url.pathname === '/pair/link') {
      if (req.method === 'POST') {
        const { handlePairLink } = await import('./pairing-routes');
        return handlePairLink(req, env);
      }
      return new Response('Method Not Allowed', { status: 405, headers: { allow: 'POST' } });
    }
    if (url.pathname.startsWith('/pairs/')) {
      const { handlePairs } = await import('./pairing-routes');
      return handlePairs(req, env, url);
    }

    // path は厳密に限定する。未知 path（撤去済みの /ferry-relay を含む）は 404。
    return new Response('Not Found', { status: 404 });
  },
  async scheduled(controller: ScheduledController, env: Env): Promise<void> {
    if (controller.cron === '* * * * *') {
      await drainPairingOutbox(env);
      return;
    }
    const result = await cleanupExpiredPairingData(env);
    console.log(JSON.stringify({ message: 'pairing temp cleanup', ...result }));
  },
};

export default worker;

function resolveLedgerMode(value: string | undefined): 'transition' | 'required' | null {
  const mode = value ?? 'transition';
  return mode === 'transition' || mode === 'required' ? mode : null;
}

function jsonResponse(status: number, body: object): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}
