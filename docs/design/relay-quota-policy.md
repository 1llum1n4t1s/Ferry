# リレー入室認可と quota

> [cf-only-migration.md](cf-only-migration.md) から分離。値の正本は `infra/cloudflare/relay/wrangler.toml`。

## 入室認可（`RELAY_AUTH_MODE=optional` / `PAIR_LEDGER_MODE=transition`）

Worker は WebSocket upgrade の前に Bearer と D1 台帳を判定し、どの経路でも quota を適用する。

- 有効な Bearer があり、D1 で participant を確認できる → auth 枠
- Bearer がない、または台帳が未移行で participant を確認できない → legacy 小枠（旧版との互換用）
- Bearer があるのに検証に失敗した → 拒否する。legacy 枠には落とさない

現行クライアントは `cfToken` を取得できないとリレーへ接続しない（fail-closed）。旧版が十分に置き換わったら両モードを `required` にして legacy 経路を廃止する。

## RelayQuotaDO

SQLite-backed DO の単一実行順序で予約を直列化する。global breaker、同時 room 数、月次とセッションの bytes / messages / duration、idle、frame 上限を入室前に予約する。

- auth と legacy のクライアントが同じ room に混在したら、lease を legacy 枠へ原子的に降格する。
- 同じ lease の offer / answer はそれぞれ 1 回だけ消費する。settle 後に同じ role で再入室しても、期限切れまで拒否する。
- quota 状態と次回 alarm は同じ transaction で確定する。待機中に世代が変わった stale lease は拒否する。
- 異常切断のときは予約分を全量消費として扱う（使い過ぎを防ぐ側に倒す）。
- breaker や設定の不備は、認証と D1 より前に遮断する。`RATELIMIT_*` は補助で、quota の正本ではない。

| 枠 | bytes | messages | duration | idle / 同時数 |
|---|---:|---:|---:|---:|
| global 月次（auth + legacy） | 500 GiB | 10,000,000 | 500 h | — |
| auth セッション | 10 GiB | 200,000 | 3 h | 5 min |
| legacy 月次 | 10 GiB | 200,000 | 10 h | — |
| legacy セッション | 256 MiB | 8,192 | 15 min | 2 min |
| global | — | — | — | 16 room / `RELAY_CIRCUIT_OPEN` |

frame 上限は 1 MiB（`RELAY_MAX_FRAME_BYTES`）。料金や無料枠に収まるかどうかは、契約プランと実際の使用量で決まるため断言しない。R2 ペイロード保管、TURN、BYO relay は採用していない。

D1 の `sessions` / `pairing_nonces` は 1h で失効し、日次の scheduled handler が削除する。`pairs` は削除しない。`/health` は binding が揃っているかだけを見て、D1 / KV へは問い合わせない。
