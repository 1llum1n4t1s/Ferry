# ペア台帳の書込・同期・削除（Firebase 期の設計）

> [firebase-auth-pair-ssot.md](firebase-auth-pair-ssot.md) から分離した履歴資料。保存先は現在 D1 `pairs` で、相手への削除通知は inbox push で行う（[cf-only-migration.md](cf-only-migration.md)）。

## 書込

- pairId は `ConnectionService.GeneratePairId` が作る（Ordinal で小さい方 + `_` + 大きい方）。`peers.json` には保存せず、使うたびに導出する。
- deviceId が小さい方が書込責任者で、書いた直後に GET して成功を確かめる。
- もう一方はペア成立の 30s 後に GET し、未作成なら自分で書く（責任者がクラッシュした場合の救済）。

## 同期（PairSyncService）

- 起動時に即時、5 分後、以降は 1h ごとに確認する。ETag は 200 のときだけキャッシュする。404 に `If-None-Match` を送ると 304 が返って「存在する」と誤判定するため。
- ローカル削除は 404 が **3 回連続**したときだけ行う。401 / 403 / 5xx / タイムアウトは「不明」として扱い、カウンタも変えない。
- 起動直後 5 分は削除判定を行わない。ただし起動時の初回確認だけは例外として判定に含める。
- 画面が前面のときだけ動かす（presence polling と同じ visibility gate）。

## 削除（ユーザー操作）

1. pairId を導出してサーバーから削除する。
2. 失敗したら `peers.json` の `pendingDeletes`（`pairId`, `lastRetryAt`, `retryCount`）に積む。起動時に 1 分 → 5 分 → 30 分 → 2h → 12h の間隔で再試行し、5 回で打ち切って警告ログを出す。
3. ローカルから削除する。

相手が 1 か月オフラインでも、起動時の確認で連続 404 が溜まり、ローカルから消える。
