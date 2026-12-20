# CF 移行の段階とテスト（履歴）

> [cf-only-migration.md](cf-only-migration.md) の詳細。Step 7 まで完了し、Firebase は撤去済み。

| Step | 作業 | 可逆性 |
|---|---|---|
| 1 | PairDO + signaling ルート + `cfToken` 発行 | デプロイを戻せば可逆 |
| 2 | DeviceDO（presence + inbox）+ D1 台帳 + pairing / pairs ルート | 可逆 |
| 3 | クライアント dual-path（`UseCloudflareSignaling`、既定 Firebase） | フラグで可逆 |
| 4 | CF 版 Bridge（Workers Static Assets、同一オリジンで `/pair/create`） | 可逆 |
| 3.5 / 4.5 | cold start 実測と、2 台実機での dual-path 検証 | — |
| 5 | 既定を CF へ切替 | フラグで可逆 |
| 6 | Firebase コード撤去（Signaling / AuthClient / SDK / rules / Bridge） | git revert |
| 7 | Firebase プロジェクト無効化。read-only で放置し、アクセスが閾値を下回ってから削除 | **不可逆**（事前に pairs をエクスポート） |

Step 6 は Step 5 の後、観測期間を数バージョン置いてから着手する決まりだった。先に消すと、配布済みのクライアントが signaling できなくなるため。

**台帳の整合**: 切替前は Firebase を真とし、CF には shadow write だけを行う。切替時に Firebase の pairs を D1 へ一括移植し（deviceId・pairId・PairSecret の組を保つ）、その後に CF を真にする。

**クライアント構成（当時）**: `CloudflareSignaling`（HTTP poll、Bearer 注入）、`CloudflareInboxClient`（指数バックオフで再接続、重複の冪等化、60s replay gate）、`CfTokenProvider`（50 分ごとに refresh）。CF 用 DTO は `System.Text.Json` SourceGen に追加した。

## テスト

- relay（vitest）: token の mint / verify、当事者でない場合の 403、sender キーの強制、nonce 検証、alarm cleanup
- quota（当時。リレー転送とともに 2026-12-20 に撤去済み）: 強整合の予約、各枠、同時 room、breaker、frame 上限、異常切断時の全量消費、invalid bearer を legacy に落とさないこと
- C#（xUnit）: poll / backoff / From 検証、inbox の再接続と replay gate、token refresh
- 2 台実機（別 NAT）: 接続経路ログ、暗号セッション確立、QR ペア成立、unpair の伝播、1h 以上の継続
