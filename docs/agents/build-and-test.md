# ビルド・テスト・CI

[AGENTS.md](../../AGENTS.md) の補足。ビルド・テスト・ローカル起動のコマンドと CI の検証範囲をまとめる。

```bash
# デバッグビルド（単体プロジェクト / ソリューション全体 Ferry.slnx）
dotnet build src/Ferry/Ferry.csproj
dotnet build Ferry.slnx          # アプリ + Ferry.Tests（StartupSmoke は含まない）

# アプリをローカル起動して実機確認する（Debug は AvaloniaUI.DeveloperTools へ接続する）
# ビルドが通っても起動時に落ちる類のバグ（DevTools 二重アタッチ等）はここでしか見つからない
dotnet run --project src/Ferry/Ferry.csproj

# リリース発行 (Native AOT、ランタイム指定が必須)
# CI は win-x64 / win-arm64 / osx-arm64 / linux-x64 / linux-arm64 の 5 ランタイムを発行する
dotnet publish src/Ferry/Ferry.csproj -c Release -r win-x64

# テスト全実行
dotnet test tests/Ferry.Tests/Ferry.Tests.csproj

# テスト単体実行（クラス名 or メソッド名でフィルタ）
dotnet test tests/Ferry.Tests/Ferry.Tests.csproj --filter "FullyQualifiedName~FileChunkerTests"

# 実ウィンドウと実サービスの回帰検証（GUI を利用できる環境で実行）
dotnet run --project tests/Ferry.StartupSmoke/Ferry.StartupSmoke.csproj -c Release -- --regressions --output docs/verification/local-regressions

# relay Worker（シグナリング / ペアリング / Bridge ページ）の型チェック + テスト
cd infra/cloudflare/relay && bun run --bun tsc --noEmit && bun run test

# relay Worker のテスト単体実行（ファイル指定 / テスト名フィルタ）
cd infra/cloudflare/relay && bun run --bun vitest run tests/signaling-ratelimit.test.ts
cd infra/cloudflare/relay && bun run --bun vitest run -t "rate limit"

# relay Worker の手動デプロイ（通常は main push で deploy-relay.yml が自動配信するので不要。
# 外部サービスを書き換え、CI の配信と重なると衝突するため、利用者の明示依頼がある場合だけ実行する）
cd infra/cloudflare/relay && bun run deploy
```

relayのtestはscript内でBunを指定する。Wranglerのdev/tailはSDK互換性のためNode.jsを明示するので、`bun run dev` / `bun run tail` の外側に `--bun` を付けない。

PR（→ main）は `.github/workflows/dotnet-build.yml`（".NET Build"）が build + test で検証する（main への push でも同じ検証を行う）。Markdown と `docs/**` だけの変更は対象外。テスト本体は再利用ワークフロー `test.yml` に置き、`release.yml` も配信前（`r2-upload` の前提）に同じテストを通す。コード変更の正否はこの CI で確認する。

**relay（`infra/cloudflare/relay/**`）の PR は `relay-check.yml`（"Relay Check"）**の `tsc --noEmit` + `bun run --bun test` で検証する。.NET の CI では relay を検証しない。同じ検証は `deploy-relay.yml`（main push）でも配信前に実行する。
