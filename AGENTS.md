# AGENTS.md

Ferry の作業規約。設計の正本は [DESIGN.md](DESIGN.md)、実装詳細は [references/architecture.md](references/architecture.md) を参照する。

## 基本コマンド

- ビルド: `dotnet build Ferry.slnx`（アプリ + Ferry.Tests）。テスト: `dotnet test tests/Ferry.Tests/Ferry.Tests.csproj`。
- 起動に関わる変更はビルドだけで終えず `dotnet run --project src/Ferry/Ferry.csproj` で実機確認する（起動時の不具合はビルドでは見つからない）。
- relay: `cd infra/cloudflare/relay && bun run --bun tsc --noEmit && bun run test`。Wrangler の dev/tail は Node.js を明示するので外側に `--bun` を付けない。
- コード変更の正否は PR CI（.NET Build / Relay Check）で確認する。

全コマンドと CI 範囲は [docs/agents/build-and-test.md](docs/agents/build-and-test.md) を読む。

## 必須の追加検証

起動時表示・言語・設定復旧・受信承認/中断・受信結果 ACK・フォルダ送信バッチ・UDP 送信枠・Bridge、または relay の認証鍵移行・ペア通知 outbox・DeviceDO 通知を変更したときは、PR CI の対象外の回帰検証が要る。対象と手順は [docs/agents/regression-checks.md](docs/agents/regression-checks.md) を読む。

## 触る前に読む文書

- 各領域で読む architecture の節: [docs/agents/architecture-map.md](docs/agents/architecture-map.md)。
- 接続・暗号・設定保存・受信承認・relay・配布を変更する前に、[docs/agents/implementation-constraints.md](docs/agents/implementation-constraints.md) の制約を読む。互換経路や保存の不変条件を壊すとペア関係や転送が失われるため。
- 依存（NuGet / relay の Bun / Dependabot）を変更する前に [docs/agents/dependency-maintenance.md](docs/agents/dependency-maintenance.md) を読む。lockfile と版の整合が必要なため。
- リリース・配信・ドメインに関わる作業の前に [docs/agents/release-and-domains.md](docs/agents/release-and-domains.md) を読む。通常の公開は版タグ `v<版>` の push で CI が行い、手元から重ねて配信すると同版の衝突になる。

## 固定の境界

- Native AOT のため JSON モデル追加時は対応する `JsonSerializerContext` を更新する。
- Firebase と旧 VPS の ferry-relay / coturn、削除済みの旧ドメイン `nephilim.jp` を実行・配信経路に戻さない。配信は `ferry.kagayoi.com`、relay Worker（シグナリング・ペアリング）は `watashiba.kagayoi.com`。リレー経由の転送（`/ferry-relay`・RelayDO・quota）は撤去済みで復活させない。

## 言語

コード内コメント、コミットメッセージ、ユーザーへの応答はすべて日本語で行う。
