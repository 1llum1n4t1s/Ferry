import type { Env } from './index';
import { jsonError } from './http';

type PairLedgerMode = 'transition' | 'required';

/** 未設定だけを旧クライアント互換とし、明示値は厳密に検証する。 */
export function pairLedgerMode(env: Env): PairLedgerMode | null {
  const configured: unknown = env.PAIR_LEDGER_MODE;
  if (configured === undefined) return 'transition';
  if (configured === 'transition' || configured === 'required') return configured;
  return null;
}

export function d1Unavailable(): Response {
  return jsonError(503, 'D1_UNAVAILABLE', 'pair ledger unavailable');
}

export function ledgerMisconfigured(): Response {
  return jsonError(503, 'PAIR_LEDGER_MISCONFIGURED', 'PAIR_LEDGER_MODE must be transition or required');
}

/**
 * 正式 pairs に pairId が登録済みかを台帳モードに従って確認する（登録済みなら null）。
 *
 * - モード不正は 503（transition へ降格しない）。
 * - D1 binding が無い場合: required は fail closed、transition は旧テスト/旧デプロイ互換で許可する。
 * - 未登録: required は `notRegistered()` の応答、transition は互換許可する。
 * - D1 例外は fail closed の 503。
 *
 * `notRegistered` は jsonError が reject ログを出すため、未登録で拒否するときだけ呼ぶ遅延生成にする。
 * `label` はログ文言の接頭辞（`sig` / `presence`）で、運用側のログ検索が依存するため変えない。
 */
export async function requireRegisteredPair(
  env: Env,
  pairId: string,
  label: string,
  notRegistered: () => Response,
): Promise<Response | null> {
  const mode = pairLedgerMode(env);
  if (!mode) return ledgerMisconfigured();
  if (!env.DB) {
    if (mode === 'required') return d1Unavailable();
    console.log(`${label} pair ledger unavailable; legacy transition allowed`, JSON.stringify({ mode }));
    return null;
  }

  try {
    const row = await env.DB.prepare('SELECT pair_id FROM pairs WHERE pair_id=?')
      .bind(pairId)
      .first<{ pair_id: string }>();
    if (row) return null;
    if (mode === 'required') return notRegistered();
    console.log(`${label} unregistered pair; legacy transition allowed`, JSON.stringify({ mode }));
    return null;
  } catch (e) {
    console.error(`${label} pair ledger D1 failed`, String(e));
    return d1Unavailable();
  }
}

/** D1 の実行結果から影響行数を取り出す。meta が無い / changes が非負の有限数でない実装差は 0 に倒して安全側に寄せる。 */
export function changesOf(result: unknown): number {
  const changes = (result as { meta?: { changes?: unknown } } | undefined)?.meta?.changes;
  return typeof changes === 'number' && Number.isFinite(changes) && changes >= 0 ? changes : 0;
}
