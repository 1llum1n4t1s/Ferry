# リリースと配信ドメイン

[AGENTS.md](../../AGENTS.md) の補足。配信の起動方法、ローカルリリース、配信ドメインをまとめる。

リリースは main の commit に付けた軽量タグ `v<版>` の push で CI（`.github/workflows/release.yml`）が全 OS を配信する。Windows は macOS / Linux の配信後に `windows-release` ジョブが承認待ちなしで `scripts/release-local.ps1` を実行し、Sigilune で署名する。配信境界は [DESIGN 詳細](../design/release-boundary.md)、詳細手順は [references/architecture.md](../../references/architecture.md) の「自動更新と配信（CI/CD）」を参照する。

製品ページの配信は `../vps-web/deploy/deploy-lp.ps1` を使う。公開ホスト・更新ファイルの既存経路を維持する。

## 配信ドメイン

屋号を **Kagayoi** に統一し、配信ドメインを `nephilim.jp` から `kagayoi.com` へ移行した。方針の全体像はユーザーグローバルの `AGENTS.md` §屋号とドメイン を参照する。

- **旧ドメイン `nephilim.jp` は 2026-12-06 に Cloudflare のゾーンごと削除済み**。旧ホスト（`ferry.nephilim.jp` / `relay.ferry.nephilim.jp`）の配信は終了しており、Redirect Rules・Worker route・custom domain も存在しない。
- 配信は `ferry.kagayoi.com`（R2 `ferry-updates`）、relay Worker（シグナリング・ペアリング）は `watashiba.kagayoi.com`（渡し場）。relay の wrangler の route は `watashiba.kagayoi.com` のみ。

### ローカルリリースの実行

R2 配布は PowerShell 7.2 以降と同梱の `scripts/R2Distribution.Common.ps1` を使う。配布に Node.js・Bun・Wrangler は不要（製品の JS ビルド要件は別途維持）。署名・転送・検証の正本は同梱の `scripts/R2Transfer.Core.cs` とし、PS helper は公開関数の互換入口とする。更新時は中核と使用する入口を同じディレクトリへ同梱する。固定名は `no-cache, must-revalidate`、バージョン付き成果物は不変として 1 年キャッシュし、payload を先、assets・RELEASES・releases を最後に送信する。

通常の公開は版タグ `v<版>` の push で起動する `release.yml` に任せ、Windows を手元から重ねて配信しない（同じ版の二重配信・不変パッケージの衝突になる）。`windows-release` ジョブは承認待ちなしで続けて走るので、完了を確認する。署名は Sigilune（`scripts/Sigilune.Common.ps1`）で、CI は `SIGILUNE_EMAIL` / `SIGILUNE_TOTP_URI` / `CLOUDFLARE_API_TOKEN` を Environment の Secrets から受け取る。

ローカル実行は配信しない検証（`-SkipUpload`）と、CI の配信が途中で止まったときの再開（`-UploadOnly`）に使う。事前に Sigilune のクラウドログインを確認し、失敗時は `sigilune status` で登録を確認するよう案内し、ログインを自動再試行しない。

```powershell
$sigilune = if ($env:SIGILUNE_EXE) { $env:SIGILUNE_EXE } else { Join-Path $env:USERPROFILE '.local\Sigilune\bin\sigilune.exe' }
& $sigilune login
if ($LASTEXITCODE -eq 0) { pwsh -NoProfile -File scripts/release-local.ps1 -SkipUpload } else { throw 'Sigilune でクラウドにログインできなかったよ。sigilune status で登録を確認してね' }
```
