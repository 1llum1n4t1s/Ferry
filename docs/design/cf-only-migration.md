# Cloudflare 単独完結 移行設計（Firebase 撤去）

> 履歴資料。Firebase は 2026-07 に撤去済みで、`UseCloudflareSignaling` フラグも撤去済み。現行の構成は [DESIGN.md](../../DESIGN.md) を参照。

2026-06 時点で、Firebase（RTDB + Custom Token Auth）の signaling / presence / pairing / pairs 台帳を Cloudflare の relay Worker + Durable Objects + D1 へ移すために書いた設計。dual-path（フラグで両経路を並存）で段階移行し、2 台実機の検証後に既定を切り替えた。

## 方針（敵対的批判で確定した制約）

1. **dual-path**: Firebase 経路を残したまま CF 経路を並存させ、実機で検証してから既定を切り替える。Firebase の削除は最後に行い、不可逆なので read-only で放置して観測してから消す。
2. **signaling / presence は DO 必須**: KV は伝播が最大 60s の eventual 整合で、`WaitForOfferExternalIp(8s)` などの待ち時間を超えるため使わない。
3. **pairing 通知だけ WebSocket push**: signaling の律速は相手の STUN / ホールパンチ処理なので poll を維持する。push の価値がある「QR スキャン直後のペア成立通知」だけ DeviceDO + WS にする。
4. **cold start を切替ゲートにする**: 東京 pin で p50 / p95 を Firebase と比較してから既定を切り替える。
5. **D1 read を台数に比例させない**: unpair は inbox push で通知し、D1 は書込時の記録と起動・復帰時の低頻度確認だけに使う。
6. **認可は一段**: Worker が ECDSA 署名を検証して自前の HMAC bearer（`cfToken`）を発行し、クライアントは Bearer で DO / D1 を叩く。

## リソース構成

| リソース | 役割 |
|---|---|
| PairDO（pairId 単位） | signaling（offer / answer / endpoint / probe）。alarm で TTL cleanup |
| DeviceDO（deviceId 単位） | presence + pairing inbox（WS push + 未読キュー） |
| RelayDO / RelayQuotaDO | WebSocket リレー本体と、入室 quota の強整合予約 |
| D1 `ferry_ledger` | sessions / pairing_nonces / pairs（永続 SSoT は pairs のみ） |
| KV `DEVICE_KEY_BINDING` | deviceId と公開鍵の first-write-wins binding |
| Workers Static Assets | Bridge QR ページ（Firebase Hosting の置き換え） |

DO のキーは `idFromName(SHA256(id + SALT))` にして、生の ID で横から入れないようにする。

## 詳細

- 認可とエンドポイント対応表（C# メソッド ↔ CF ルート）: [cf-signaling-endpoints.md](cf-signaling-endpoints.md)
- リレー入室認可と quota の枠: [relay-quota-policy.md](relay-quota-policy.md)
- 段階移行の Step、台帳整合、テスト: [cf-migration-steps.md](cf-migration-steps.md)
