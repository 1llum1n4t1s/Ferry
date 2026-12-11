# Firebase Custom Token Auth + ペア削除 SSoT 設計（v2）

> 履歴資料（対象 v1.0.62、2026-06-19）。Firebase はその後撤去され、認可と台帳は Cloudflare（D1 / DO）へ移った（[cf-only-migration.md](cf-only-migration.md)）。現行は [DESIGN.md](../../DESIGN.md) を参照。

## 動機

1. ペアを削除してもローカルの `peers.json` から消えるだけで、相手側に残骸が残っていた。
2. 厳格な rules を書いていたが、Anonymous Auth では `auth.uid` が deviceId と一致しないため deploy できなかった（rere #D-001a）。
3. 匿名の Bridge が任意の deviceId 配下の `pairings/` に書けてしまい、Ghost peer を注入できた（Codex P2 #3318454466）。

これらを Custom Token Auth 一式でまとめて解決する。暗号配線（#D-001b）と差分レジュームは対象外。

## 主な判断

| 判断点 | 採用 |
|---|---|
| トークン発行 | 既存の relay Worker に同居。SA 鍵は Worker だけが持つ |
| deviceId の証明 | `DeviceIdentity` の P-256 鍵で ECDSA 署名（IEEE P1363 raw）。KV に first-write-wins で binding |
| Bridge の認可 | `/pair/token` で、session の PairingNonce に紐付けた 5 分期限の Custom Token を発行（匿名を排除） |
| `pairings` 構造 | `pairings/$deviceId/$pid` の端末別 inbox。両端末分を atomic multi-path update で書く |
| `pairs/{pairId}` | 当事者だけが読み書きできる永続 SSoT。rules は 32 hex の形式検証 + `beginsWith` / `endsWith` で照合（`contains` は誤一致するため使わない） |
| 書込責務 | deviceId が Ordinal で小さい方。大きい方は 30s 後に確認して代わりに書く |
| 同期周期 | 起動時に即時 + 5 分後 + 以降 1h ごと（ETag） |
| identity 紛失 | `401 DEVICE_PUBKEY_MISMATCH` で clean slate モーダルを出す |
| rules の deploy | v1.0.62 の配布と presence `Version` の確認が済んでから手動で行う（不可逆） |

## 詳細

- トークン発行、クライアントの認証フロー、紛失リカバリー: [firebase-custom-token-auth.md](firebase-custom-token-auth.md)
- ノード構造、rules、脅威モデル: [firebase-rules-and-nodes.md](firebase-rules-and-nodes.md)
- `pairs` の書込・同期・削除キュー: [pair-deletion-sync.md](pair-deletion-sync.md)
- 移行順序、実機チェック、ロールバック: [firebase-auth-rollout.md](firebase-auth-rollout.md)
