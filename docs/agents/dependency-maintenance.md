# 依存関係の保守

[AGENTS.md](../../AGENTS.md) の補足。NuGet・relay・Dependabot の依存管理をまとめる。

- NuGet の直接依存は `src/Ferry/Ferry.csproj` と `tests/Ferry.Tests/Ferry.Tests.csproj`、解決結果は各ディレクトリの `packages.lock.json` で管理する。参照変更時は対応する lockfile も更新し、Avalonia 本体・Desktop・Fluent・Fonts.Inter の版を揃える。
- `tests/Ferry.StartupSmoke/` は本体へのプロジェクト参照を持ち、独自の `packages.lock.json` も照合する。Dependabot の NuGet 対象にも含める。
- relay は `infra/cloudflare/relay/package.json`、`bun.lock`、`bunfig.toml` を照合する。依存の正本は `bun.lock` とし、Bun の版は `package.json` の `packageManager` を正本にする（CI は `oven-sh/setup-bun` の `bun-version-file` でこれを読むため、版を別に書かない）。インストールは同ディレクトリで `bun --no-env-file --no-install --bun run bun install --frozen-lockfile --no-save --network-concurrency=4`。公式 Bun shim を使い、許可した lifecycle に外部 Node を要求しない。依存更新時は `trustedDependencies`、リリース待機の例外を確認し、型チェックとテストを実行する。
- Dependabot は `.github/dependabot.yml` で GitHub Actions、上記 3 つの NuGet プロジェクト、relay の Bun 依存（`package-ecosystem: bun`）を監視する。プロジェクト追加・移動時は更新対象も照合する。
