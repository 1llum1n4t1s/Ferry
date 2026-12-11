# Ferry 設計

現在のシステムの責務と境界の要点をまとめる。詳細は下記の各文書、実装詳細は [`references/architecture.md`](references/architecture.md)、開発・検証・リリース手順は [`AGENTS.md`](AGENTS.md) と [`CONTRIBUTING.md`](CONTRIBUTING.md) を正本とする。

## 目的と範囲

Ferry は、2 台の PC を QR コードまたはワンタイムコードでペアリングし、ファイルまたはフォルダを直接転送するデスクトップアプリである。チャット、サーバー上のファイル保管、クラウド同期は対象に含めない。

転送経路は TCP 直結、STUN を使った UDP ホールパンチ、Cloudflare WebSocket リレーの順に試行する。Cloudflare はペアリング、シグナリング、プレゼンス、着信通知と最終手段の中継を担うが、通常のファイル本体は PC 間で直接流す。

## 構成の要点

- クライアントは .NET 11 / Avalonia（Native AOT、Windows・macOS・Linux）で、UI・ペア管理・接続確立・暗号ハンドシェイク・転送・自動更新を担う。サービスは `App.axaml.cs` で手動に組み立て、DI コンテナは使わない。
- バックエンドは `watashiba.kagayoi.com` の relay Worker と Durable Objects（PairDO / DeviceDO / RelayDO / RelayQuotaDO）、D1 `ferry_ledger` に集約する。ファイル本体はサーバーに永続保管しない。
- 配布物は R2 `ferry-updates`（`ferry.kagayoi.com`）から Velopack で配信する。

## 詳細文書

- [components.md](docs/design/components.md): 責務・境界と起動時の画面状態。
- [data-flows.md](docs/design/data-flows.md): ペアリング・接続確立・転送・プレゼンスの流れ。
- [data-ownership.md](docs/design/data-ownership.md): データの正本・寿命と認証鍵移行。
- [invariants.md](docs/design/invariants.md): 接続・認証・転送・配信で崩してはならない不変条件。
- [design-decisions.md](docs/design/design-decisions.md): 採用済み設計判断の理由とトレードオフ。
- [release-boundary.md](docs/design/release-boundary.md): 配信経路と成果物検証の境界。
- [cf-only-migration.md](docs/design/cf-only-migration.md): Firebase / 旧 VPS から Cloudflare 単独構成へ移行した経緯。
- [firebase-auth-pair-ssot.md](docs/design/firebase-auth-pair-ssot.md): 撤去済みの Firebase 認証・ペア正本設計（履歴資料）。
- [rere-deferred-implementation-plan.md](docs/design/rere-deferred-implementation-plan.md): 2026-06 のレビューで保留した実装項目の計画（履歴資料）。
- [cf-migration-steps.md](docs/design/cf-migration-steps.md): CF 移行の段階とテスト（履歴資料）。
- [cf-signaling-endpoints.md](docs/design/cf-signaling-endpoints.md): CF 移行時の認可とエンドポイント対応（履歴資料）。
- [relay-quota-policy.md](docs/design/relay-quota-policy.md): リレー入室認可と quota。
- [firebase-auth-rollout.md](docs/design/firebase-auth-rollout.md): Firebase Auth 導入の移行順序・ロールバック（履歴資料）。
- [firebase-custom-token-auth.md](docs/design/firebase-custom-token-auth.md): Firebase Custom Token 認証（履歴資料）。
- [firebase-rules-and-nodes.md](docs/design/firebase-rules-and-nodes.md): Firebase ノード構造・rules・脅威モデル（履歴資料）。
- [pair-deletion-sync.md](docs/design/pair-deletion-sync.md): ペア台帳の書込・同期・削除（Firebase 期の設計）。
- [secure-channel-plan.md](docs/design/secure-channel-plan.md): E2E 暗号配線の計画（履歴資料）。
- [udp-reliability-plan.md](docs/design/udp-reliability-plan.md): UDP 信頼性レイヤーとリレー backpressure の計画。
- [deterministic-role-plan.md](docs/design/deterministic-role-plan.md): 同時接続時の role 決定論化の計画。
- [differential-resume-plan.md](docs/design/differential-resume-plan.md): 差分レジュームの計画。
