# Ferry 運用 Runbook

本番運用時の障害対応 / 復旧 / リリース時のロールバック手順を集約。
rere レビュー #F-008 / #F-015 対応で新設。

> **2026-07 全面改訂 (rere #C-15)**: Firebase は 2026-07 に完全撤去済み（プロジェクト `ferry-edf09`
> はシャットダウン済み）だが、本 runbook は Firebase 時代の記述のまま残っていた。
> `relay-healthcheck.yml` が障害検知時に自動生成する Issue はこの runbook のシナリオ B へ誘導するため、
> 障害対応の初動で**必ず読まれる**経路に組み込まれている。存在しない Firebase Console を確認しに行く
> 事故を防ぐため、現行の Cloudflare 単独構成へ書き直した。

---

## 📋 目次

1. [システム構成の把握](#システム構成の把握)
2. [障害対応フロー (Day-2 Ops)](#障害対応フロー)
3. [リリース後 rollback 手順](#リリース後-rollback-手順)
4. [Secret rotation 手順](#secret-rotation-手順)
5. [障害シナリオ別 runbook](#障害シナリオ別-runbook)
6. [監視・ヘルスチェック](#監視ヘルスチェック)

---

## システム構成の把握

障害の切り分けに必要な最小限の構成。詳細は [`DESIGN.md`](../../DESIGN.md) と [`references/architecture.md`](../../references/architecture.md) を参照。

| コンポーネント | 実体 | 落ちると何が起きるか |
|---|---|---|
| **relay Worker** (`watashiba.kagayoi.com`) | Cloudflare Workers | 下記すべての土台。全機能停止 |
| ├ 認証 `/auth/token` | 自前 HMAC bearer (cfToken, 1h) + ECDSA 署名チャレンジ、D1 `device_key_bindings` | 鍵不一致は 401。移行中の未 import や D1 障害は 503 となり、token 更新・新規接続に影響 |
| ├ シグナリング `/sig/*` | **PairDO** (Durable Object) | 接続確立不可（既存転送は継続） |
| ├ presence / inbox | **DeviceDO** (Durable Object) | オンライン表示が消え、接続ノックが届かず着信が遅延 |
| └ ペア台帳 `/pairs/*`・`/pair/*` | **D1** `ferry_ledger` | 新規ペアリング不可。`/pairs` 404 が続くと remote-unpair 誤検知の恐れ |
| **Bridge ページ** | 同 Worker の Static Assets (`public/`) | QR ペアリング不可（コード貼付ペアリングは可） |
| **配信** (`ferry.kagayoi.com`) | Cloudflare R2 `ferry-updates` | 自動更新・新規ダウンロード不可 |
| **ランディング** | VPS `/srv/www/lp/ferry/`（Cloudflare 中継あり） | サイト閲覧不可（アプリ動作には影響なし） |

**接続は 2 段**: TCP 直結（LAN / IPv6）→ UDP ホールパンチ（STUN）。両方失敗したら接続失敗で、
リレー経由の転送はない（2026-12-20 に撤去）。両側が CGNAT / symmetric NAT の環境では転送できない。

**ログの場所（OS 別）**:

| OS | パス |
|---|---|
| Windows | `%LOCALAPPDATA%\Ferry\logs\Ferry_YYYYMMDD.log` |
| macOS | `~/Library/Logs/Ferry/Ferry_YYYYMMDD.log` |
| Linux | `~/.local/share/Ferry/logs/Ferry_YYYYMMDD.log` |

Release ビルドは Info 以上を出力し 7 日保持。アプリのトレイメニュー →「ログフォルダを開く」でも到達できる。
ログ内の deviceId / pairId / IP / ファイル名はマスク済み（`Util.Logger` の Mask* 群）。

---

## 障害対応フロー

### 初動 5 分で確認すること

1. **影響範囲確認**: 全ユーザー影響か、特定環境（CGNAT・特定 OS・特定バージョン）のみか

2. **`/health` を叩く**（設定と binding の readiness を確認する）

   ```bash
   curl -s -w "\nHTTP %{http_code}\n" https://watashiba.kagayoi.com/health
   ```

   - `HTTP 200` + `OK` → 必須設定と binding の readiness は正常。D1 / KV への実アクセスは行わないため、アクセス障害は各ルートの応答とログで切り分ける
   - `HTTP 503` + `{"ok":false,"failed":["D1"]}` → **`failed` 配列が設定・binding の不備を示す**。シナリオ B へ
   - 応答なし / 5xx → Worker 自体かルーティングの問題。シナリオ B へ

3. **症状から当たりをつける**

   | 症状 | 疑う場所 |
   |---|---|
   | ペアリングできない | D1 (`/pair/*`)、cfToken、Bridge ページ → シナリオ A |
   | 相手がずっとオフライン表示 | DeviceDO (presence)、cfToken 失効 → シナリオ B |
   | ペア済みだが転送が始まらない | TCP / UDP のどちらも確立できていない → シナリオ C |
   | 転送が途中で切れる | 接続の half-open / 回線断 → シナリオ D |
   | 自動更新失敗 | R2 / Velopack manifest → シナリオ E |

4. **サーバー側ログを見る**（拒否理由まで残る）

   ```bash
   cd infra/cloudflare/relay && bun --no-env-file --no-install run tail
   ```

   `reject` 行に `{status, code, message}` が出る（`BAD_SIGNATURE` / `DEVICE_PUBKEY_MISMATCH` /
   `CLOCK_SKEW` / `EXPIRED_SESSION` / `DEVICE_RATE_LIMIT` など）。
   Durable Object の例外は `PairDO error` / `DeviceDO error` として出る。

   > ⚠️ クライアントログに `SDP ポーリングエラー(CF, answer): ... 429: DEVICE_RATE_LIMIT` が出て
   > いる場合、続く「相手から応答がありません」は**相手のオフラインではなく送信側の枠切れ**。
   > `/sig/*` は `RATELIMIT_SIG`（600/60s）を使う設計で、`RATELIMIT_DEVICE`（30/60s）を流用すると
   > 接続 1 回（≒52 req）で自己閉塞する。`wrangler.toml` の binding を確認する。

5. **クライアントログを回収**（上表のパス。障害発生時刻の前後 60 分）

6. **Status pages**
   - Cloudflare: <https://www.cloudflarestatus.com/>
   - GitHub Actions: <https://www.githubstatus.com/>

---

## リリース後 rollback 手順

### Velopack 更新の rollback

> ⚠️ **重要**: `release.yml` と `scripts/release-local.ps1` の cleanup は、manifest 参照分と
> **直近 2 バージョン**（`KEEP_VERSIONS` / `$KeepVersionCount`）を除く**バージョン文字列付きの全オブジェクト**
> を削除する。旧実装の `.nupkg` 限定ではないので、zip / deb / rpm / AppImage も 2 世代を超えると消える。
> 削除済みオブジェクトは復元できないため、**踏み台バージョンの redeploy** で対処する。

**手順**:

1. `Directory.Build.props` の `<Version>` を **rollback したい旧バージョンより 1 patch 上** に変更
   （例: 1.0.70 で問題発覚 → 1.0.71 として 1.0.69 のコードを再リリース）
2. 該当バージョンのコードを取り出す（`git checkout <旧 commit> -- src/`）
3. main へ push した commit に軽量タグ `v<新バージョン>` を付けて push → `release.yml` が macOS / Linux を配信
4. Windows は同じ run の `windows-release` ジョブが承認待ちなしで続けて走る（Sigilune で CI 署名）
5. R2 に新 manifest が配置 → ユーザーは次回 `Check4Update` でこちらを取得

**TODO**: R2 cleanup を「archive/ への移動」に変更すれば、`archive/<old-version>` を manifest に
書き戻すことで即時 rollback が可能になる（rere #F-008 根本修正案）。

### relay Worker の rollback

```bash
cd infra/cloudflare/relay

# 直近 deploy 履歴を確認
bun run --bun wrangler deployments list

# 1 つ前の deploy へ rollback
bun run --bun wrangler rollback
```

> ⚠️ `wrangler rollback` は **Worker のコードだけ**を戻す。D1 スキーマは戻らない（下記参照）。

> ⚠️ `wrangler.toml` の migration `v5`（`deleted_classes = ["RelayDO", "RelayQuotaDO"]`、リレー転送の撤去）を含む版を配信すると、
> 両クラスの保存状態は削除される。`deploy-relay.yml` は `infra/cloudflare/relay/**` の main push で自動配信するため、
> `v5` を main へ入れる前に配信してよいかを人が判断する。

### D1 スキーマの適用と rollback

> ⚠️ **relay Worker のデプロイ（`Deploy-CloudflareWorker.ps1`）は D1 スキーマを適用しない**。`wrangler.toml` の `[[migrations]]` は
> **Durable Object クラス**の migration であって D1 とは無関係。混同すると「コードは新しいのに
> スキーマが古い」状態を見落とす。

```bash
cd infra/cloudflare/relay

# スキーマ適用（手動。CI からは実行されない）
bun run --bun wrangler d1 execute ferry_ledger --remote --file=schema.sql

# 現在のスキーマを確認
bun run --bun wrangler d1 execute ferry_ledger --remote --command "SELECT name, sql FROM sqlite_master WHERE type='table'"

# 行数の確認（ペア台帳が消えていないか）
bun run --bun wrangler d1 execute ferry_ledger --remote --command "SELECT COUNT(*) FROM pairs"
```

**スキーマ変更を含む PR を main にマージする場合の順序**:

1. **先に** `wrangler d1 execute` でスキーマを適用（既存列・データを維持した追加にする）
2. その後にコードを push（`deploy-relay.yml` が自動配信）

逆順にすると、新コードが旧スキーマを触って `/pair/create`・`/pairs/*` が全ユーザーで失敗する。

認証鍵の KV → D1 移行では、スキーマ追加だけで通常運用へ戻さない。`auth_key_migration` は初期 `importing` であり、D1 に未 import の端末は新規 / 既存を区別せず 503 `AUTH_BINDING_UNAVAILABLE` となる。これは誤った 401 から端末の `IdentityLost` を起こさないための保全である。旧 writer の物理停止・drain 又は下記の論理フェンス、operator が正本として承認した immutable snapshot の import、SHA・件数・全行一致と競合ゼロの確認、明示的な `ready` の順で切り替える。既存端末の再認証に一時的な影響が出るため、先に移行用の保守時間を確保する。詳細は [relay の移行手順](../../infra/cloudflare/relay/README.md) を参照する。

KV の positive / negative はともに古い値を返し得る。単発の一覧取得、固定秒数の待機、一覧の反復一致から import の完全性を自動認定しない。検証済み snapshot の取得・本番 import・deploy は、ローカルの移行回帰とは別の操作である。D1 を正本にした後は、KV に新しい登録が戻る旧コードへの `wrangler rollback` を行わない。D1 の正本を維持する修正版で復旧する。

物理 drain を証明できない場合は `--writers-frozen` を使わず、明示承認したカットオフ snapshot を正本とする論理フェンスを用いる。
2026-11-01 の承認対象は保存済み 10 鍵、raw SHA256 `aeadbfff25404b3a847a14a7a7757ee39aa7d45f2caa71a0d905502494e895aa`。
これは KV 全件の収束や旧 isolate の停止を証明したという意味ではない。

1. schema を追加し `importing` を維持する。snapshot の取得元・承認者・カットオフを記録する。旧 KV は削除しない。
2. KV writer のない D1 認証コードと、新 `SESSION_HMAC_SECRET` を含む非公開 JSON を同じ version へ upload する。
   `cd infra/cloudflare/relay && pwsh -NoProfile -File scripts/Deploy-CloudflareWorker.ps1 -ConfigPath wrangler.toml -SecretsFile <非公開JSON>`
   を使う（[公式手順](https://developers.cloudflare.com/workers/configuration/secrets/)、手順は [relay README](../../infra/cloudflare/relay/README.md#論理フェンスでの切替) と同じ）。
   secret 単独の先行更新はしない。upload だけで配信完了としない。
3. 実 deployment / version ID とその配信 100% を確認する。同一当事者の期限内 token を旧・新 HMAC で作り、
   同じ `GET /pairs/{canonicalPairId}` で旧 401 `BAD_TOKEN`、新 200 又は 404 `NOT_FOUND` を確認する。
   `/auth/token` の 503 や health 200 をこの認可確認の代用にしない。秘密値と token は証跡へ入れない。
4. [README の証跡 schema / CLI](../../infra/cloudflare/relay/README.md#論理フェンスでの切替) に従い
   `--legacy-writers-fenced --fence-version <実UUID> --fence-evidence <JSON> --snapshot-approved --snapshot-provenance <説明>` を指定し、
   raw SHA / 件数 / 全 D1 行一致 / 競合0を確認して明示 `--activate` する。CLI は operator 証跡を検査・保存し、配信状態を自動観測しない。

旧実行が遅れて KV を更新しても D1 へ取り込まず、遅れて発行した旧 HMAC token は新 version で拒否する。
既存 WebSocket、認可済み in-flight、発行済み pairing nonce の失効は保証しない。
snapshot 後の KV 値を自動 import しない。フェンス後は旧 HMAC や旧 KV writer への rollback を禁止する。

ペア通知の outbox 再送は毎分、session / nonce の cleanup は従来の日次 cron で実行する。片側 DeviceDO が失敗しても nonce や pair を巻き戻さず、宛先別に未配送行を残す。配送期限は元の作成時刻から 1 時間であり、再送で延長しない。調査時は `pairing_outbox` の `attempts` / `next_attempt_at` と Worker ログの配送延期を確認し、解除・再ペア後の古い通知を手動で復活させない。

**バックアップ**: `pairs` テーブルは永続 SSoT（消えると全ユーザーのペアが失われる）。
Cloudflare D1 の Time Travel（過去 30 日の任意時点へ復元）が使える。

```bash
# 復元可能な時点を確認
bun run --bun wrangler d1 time-travel info ferry_ledger

# 指定時刻へ復元（破壊的。実行前に必ず影響範囲を確認する）
bun run --bun wrangler d1 time-travel restore ferry_ledger --timestamp <ISO8601>

# 手動エクスポート（リリース前など、節目で取っておく）
bun run --bun wrangler d1 export ferry_ledger --remote --output ferry_ledger_$(date +%Y%m%d).sql
```

### ランディングページの rollback

編集元は `../vps-web/tools/lp/templates/`、配信 HTML は `../vps-web/lp/ferry/`。
復旧対象の既知の正常版を `vps-web` 側で確認し、配信 HTML を復元して
`../vps-web/deploy/deploy-lp.ps1` の現行手順で Ferry を再配信する。
引数と配信後の確認は同スクリプトと `vps-web` の作業規約に従う。
公開実体は VPS の `/srv/www/lp/ferry/`。公開 URL と既存 R2・ライセンス経路を維持する。

---

## Secret rotation 手順

### SESSION_HMAC_SECRET（cfToken の署名鍵）

> ⚠️ **全機能に影響する**。ローテーションすると稼働中クライアントの cfToken が即座に無効になる。
> v1.0.70 以降のクライアントは 401 を受けた時点でトークンを破棄して再取得するので**即時復旧**するが、
> それ以前のバージョンは自クロックの有効期限（最大 1h）まで古いトークンを使い続け、
> refresh ループ（約 50 分周期）が回るまで 401 のままになる。

1. **新シークレット生成**: `openssl rand -hex 32`
2. **Workers Secret 更新**: `secret put` で単独更新せず、新しい値を含む非公開 JSON を Worker のコードと同じ version へ upload する（`cd infra/cloudflare/relay && pwsh -NoProfile -File scripts/Deploy-CloudflareWorker.ps1 -ConfigPath wrangler.toml -SecretsFile <非公開JSON>`。[relay README](../../infra/cloudflare/relay/README.md#論理フェンスでの切替) と同じ手順）。JSON は secret 値を含むので証跡へ転載しない
3. **即座に確認**: `curl -s https://watashiba.kagayoi.com/health` が 200 であること（未設定だと 503 で `failed:["SESSION_HMAC_SECRET"]`）
4. **クライアント影響の確認**: `wrangler tail` で `reject` の `BAD_TOKEN` が一時的に増え、数分で収束することを確認

### SALT（pairId の DO 名ハッシュ用）

1. **新 SALT 生成**: `openssl rand -hex 32`
2. **Workers Secret 更新**: `cd infra/cloudflare/relay && node ./node_modules/wrangler/bin/wrangler.js secret put SALT`（relay README の初期設定と同じ Node.js 経由の呼び出し。値は対話プロンプトへ貼る）
3. ⚠️ **進行中のシグナリング・presence・inbox 接続は途切れる**（PairDO / DeviceDO の名前が変わり別インスタンスになるため）。確立済みの TCP / UDP 転送はファイル本体が Worker を通らないので続く。閑散時間に実施する
4. クライアント側の変更は不要（pairId のハッシュ化は relay 内部のみ）

### CLOUDFLARE_API_TOKEN

1. **新トークン作成**: <https://dash.cloudflare.com/profile/api-tokens>
   - 権限: `Workers R2 Storage:Edit` + `Workers Scripts:Edit` + `D1:Edit`
   - スコープ: 対象アカウントのみ
2. **GitHub Secrets 更新**: Settings → Secrets and variables → Actions → `CLOUDFLARE_API_TOKEN`（Environment `release` の同名 Secret も。Windows の署名リリースが使う）
3. **ローカル側も更新**: `D:\Dev\Secret\secrets.json` の `cloudflare.api_token`
   （`scripts/release-local.ps1` が実行時に読む）
4. **動作確認**: `deploy-relay.yml` を `workflow_dispatch` で手動実行して通ることを確認
5. **旧トークン revoke**: Cloudflare ダッシュボードで Delete

### CLOUDFLARE_ACCOUNT_ID

通常 rotation 不要（アカウント変更時のみ）。

### Apple 署名 / 公証関連（macOS リリース用）

`velopack.yml` が使う Apple Secrets（証明書 .p12 ×2、app-specific password 等）。
手順は [`docs/operations/macos-signing.md`](macos-signing.md) を参照。

### 漏洩時の対応

- **GitHub Secrets が漏洩した可能性**: 即時 revoke → 新トークン作成 → GitHub Secrets 更新 の順
- **チャット等に貼ってしまった場合**: 漏洩トークンを生かしたまま新トークンを作らない（revoke → 再発行 → 再保存）
- **`SESSION_HMAC_SECRET` 漏洩**: 任意の deviceId を騙る cfToken を偽造できるため**最優先で rotation**

---

## 障害シナリオ別 runbook

### シナリオ A: 「全ユーザーがペアリングできない」

**想定原因**:

1. D1 (`ferry_ledger`) の障害・スキーマ不整合
2. `/auth/token` が通らない（`SESSION_HMAC_SECRET` 消失、D1 鍵正本の障害、認証鍵の移行未完了）
3. Bridge ページ（Static Assets）の配信失敗 — QR 経路のみ影響
4. `deploy-relay.yml` の失敗でコードが古いまま

**確認手順**:

```bash
# 1. 設定・binding の readiness（failed 配列が不備を示す。D1 / KV への実アクセスは行わない）
curl -s https://watashiba.kagayoi.com/health

# 2. D1 のテーブルと行数
cd infra/cloudflare/relay
bun run --bun wrangler d1 execute ferry_ledger --remote --command "SELECT COUNT(*) FROM pairs"
bun run --bun wrangler d1 execute ferry_ledger --remote --command "SELECT COUNT(*) FROM sessions"

# 3. 拒否理由をリアルタイムで見る（BAD_SIGNATURE / CLOCK_SKEW 等が出る）
bun --no-env-file --no-install run tail

# 4. Bridge ページが配信されているか
curl -s -o /dev/null -w "%{http_code}\n" https://watashiba.kagayoi.com/

# 5. 本番のコードが最新か
gh run list --workflow deploy-relay.yml --limit 3
```

**復旧手順**:

- (1) スキーマ不整合なら `wrangler d1 execute --file=schema.sql` を実行。データ消失なら Time Travel で復元
- (2) `/health` の `failed` に応じて `node ./node_modules/wrangler/bin/wrangler.js secret put <名前>` で再設定（`cd infra/cloudflare/relay` で実行。SESSION_HMAC_SECRET は単独で更新せず、上記の `-SecretsFile` 付き `Deploy-CloudflareWorker.ps1` を使う）
- (3) `Deploy-CloudflareWorker.ps1`（`cd infra/cloudflare/relay && bun run deploy`）で Static Assets ごと再配信。外部サービスを書き換えるため、利用者の明示依頼がある場合だけ実行する
- (4) `deploy-relay.yml` を再実行。型チェック / テストで落ちているなら**まずそれを直す**（本番配信のゲート）

> 💡 `CLOCK_SKEW` が多発している場合はサーバー障害ではなく**ユーザー PC の時計ずれ**。
> v1.0.70 以降のクライアントはサーバーが返す `serverTime` で自動補正して再試行する。

### シナリオ B: 「relay Worker に繋がらない / オンライン表示が出ない」

**想定原因**:

1. `Deploy-CloudflareWorker.ps1`（CI の自動配信を含む）の途中失敗、または Worker 自体の障害
2. Secret（`SALT` / `SESSION_HMAC_SECRET`）消失
3. Cloudflare Workers の課金・上限超過
4. Durable Object の障害（PairDO / DeviceDO）

**確認手順**:

```bash
# 依存込みの健康診断（503 なら failed 配列を見る）
curl -s -w "\nHTTP %{http_code}\n" https://watashiba.kagayoi.com/health

# リアルタイムログ（DO の例外は "PairDO error" / "DeviceDO error" で出る）
cd infra/cloudflare/relay && bun --no-env-file --no-install run tail

# デプロイ履歴
bun run --bun wrangler deployments list
```

**復旧手順**:

- (1) `bun run --bun wrangler rollback` または `Deploy-CloudflareWorker.ps1` での再配信（`deploy-relay.yml` の再実行を含む）
- (2) `/health` の `failed` を見て `node ./node_modules/wrangler/bin/wrangler.js secret put <名前>` で再設定（SESSION_HMAC_SECRET は単独で更新せず、`-SecretsFile` 付きの `Deploy-CloudflareWorker.ps1` を使う）
- (3) <https://dash.cloudflare.com/> で Workers の使用量・請求状況を確認
- (4) `wrangler tail` の DO 例外を確認。TCP/UDP 直結は影響を受けないので、ユーザーには
      「同じ LAN なら転送できる」旨を案内できる

> 💡 **オンライン表示だけ出ない**場合は DeviceDO（presence / inbox）が疑わしい。
> 転送そのものは presence を必要としないので、相手を選んで送信すれば動くことがある。

### シナリオ C: 「ペアリングは成功するが転送が始まらない」

**想定原因**:

1. ファイアウォール未許可（`FirewallHelper` 失敗 / macOS のローカルネットワーク許可拒否）
2. STUN 両方（Cloudflare + Google）失敗
3. TCP 直結と UDP ホールパンチの両方が失敗している（両側が CGNAT / symmetric NAT 等）。リレー経由の転送はないので、この場合は転送できない
4. 接続ノックが届かず着信検知が遅延している

**確認手順**:

```bash
# STUN 疎通
nslookup stun.cloudflare.com
nslookup stun.l.google.com
```

クライアントログ（OS 別パスは上表）で以下を確認:

- `接続完了！ 経路:` — `Direct`（TCP 直結）/ `StunAssisted`（UDP ホールパンチ）のどちらで確立したか。出ずに失敗した場合は両段が不成立
- `TCP 直接接続失敗` / `TCP 直接接続タイムアウト` / `UDP ホールパンチ（Offer 側|Answer 側）失敗` — どの段で止まっているか。両方出ていれば TCP / UDP 両方失敗
- `CF inbox WebSocket 接続成立`（Debug）— ノック経路が生きているか

**復旧手順**:

- (1) Windows は Defender ファイアウォールの受信許可、macOS は「システム設定 → プライバシーとセキュリティ →
      ローカルネットワーク」で Ferry を許可、Linux は ufw/firewalld を手動許可
- (2) 別 STUN サーバーの検討（`AppConstants` の STUN URL）
- (3) TCP / UDP の両方が失敗する場合の切り分け: 同じ LAN で試して成功するなら Ferry 側の障害ではなく、回線側の NAT 条件が原因。
      symmetric NAT / CGNAT 環境同士ではホールパンチが成立せず、リレーへのフォールバックもないため**転送できない**（仕様）。
      両端が IPv6 で到達できる構成（相手側の FW が inbound を許可する IPv6 TCP 直結）か、NAT の緩い回線への切り替えを案内する
- (4) v1.0.70 以降は inbox WS に KeepAlive タイムアウトがあり half-open を検出する。
      それ以前は最大 15 秒の安全網ポーリング待ちになるので、更新を案内する

### シナリオ D: 「大きいファイルの転送が途中で切れる」

転送の本体は PC 間の TCP / UDP で、Worker を通らない。サーバー側（Cloudflare）の障害は転送中の切断の原因にならない。

**想定原因**:

1. 経路の half-open（回線が黙って死んだ）
2. 受信側のディスク空き容量不足

**確認手順**:

クライアントログで:

- `接続完了！ 経路:` — `Direct`（TCP）か `StunAssisted`（UDP）か
- 切断のタイミング（転送開始からの経過秒）

**復旧手順**:

- (1) v1.0.70 以降へ更新（KeepAliveTimeout により half-open を検出）
- (2) 受信側の空き容量を確認（承認時に `SetLength` で事前確保するため、承認時点でエラーになる）
- (3) 再送する（レジュームは先頭からの再送）

### シナリオ E: 「自動更新が失敗する / 新規ダウンロードできない」

**想定原因**:

1. R2 の manifest とオブジェクトの不整合（cleanup の誤削除・部分失敗）
2. R2 の含有枠超過で書き込み失敗
3. リリース CI の途中失敗

**確認手順**:

```bash
# 全 5 チャンネルの manifest
for ch in win-x64 win-arm64 osx-arm64 linux-x64 linux-arm64; do
  printf "%-12s " "$ch"
  curl -s -o /dev/null -w "HTTP %{http_code}\n" "https://ferry.kagayoi.com/releases.$ch.json"
done

# 固定名インストーラ（ランディングページの参照先）
curl -s -o /dev/null -w "%{http_code}\n" -r 0-0 https://ferry.kagayoi.com/Ferry-win-x64-Setup.exe

# リリース CI の結果
gh run list --workflow release.yml --limit 3
```

**復旧手順**:

- (1) 対象バージョンを再リリース（踏み台バージョン。上記 rollback 手順）
- (2) Cloudflare ダッシュボードで R2 の使用量を確認し、不要な古い世代を手動削除
- (3) 失敗ジョブのログを確認して再実行。**cleanup の部分失敗は `::warning::` とジョブサマリに出る**
      （v1.0.70 以降）ので、成功扱いでも警告が出ていないか確認する

---

## 監視・ヘルスチェック

### 自動監視

`.github/workflows/relay-healthcheck.yml` が 15 分間隔で:

- `https://watashiba.kagayoi.com/health` への HTTP 200 確認
- 失敗時に Issue 自動作成（本文からこの runbook のシナリオ B へ誘導）
- HTTP 応答前の通信失敗は `HTTP 000` と curl 終了コード・エラー内容を Issue に記録

`/health` は必須設定と D1 / KV の binding の readiness を確認し、不備を
`failed` 配列で返す。D1 / KV への実アクセスは発行しないため、200 でもアクセス障害は
各ルートの応答とログで切り分ける。

### 監視の穴（把握しておくこと）

| 項目 | 状態 |
|---|---|
| R2 のストレージ使用量 | **監視なし**。含有枠超過は書き込み失敗まで気付けない |
| 接続ノックの到達率 | `wrangler tail` の `knock` 行で `delivered` を確認できるが、集計・アラートはなし |
| 転送成功率 | クライアント側ログのみ。サーバー側に指標なし |
| D1 の行数増加 | `sessions` / `pairing_nonces` は読み取り時に TTL 判定するだけで sweeper がない |

### 手動監視ダッシュボード

| 対象 | URL |
|------|-----|
| Cloudflare Workers | <https://dash.cloudflare.com/?to=/:account/workers/services/view/ferry-relay> |
| Cloudflare D1 | <https://dash.cloudflare.com/?to=/:account/workers/d1> |
| Cloudflare R2 | <https://dash.cloudflare.com/?to=/:account/r2/buckets/ferry-updates> |
| GitHub Actions | <https://github.com/1llum1n4t1s/Ferry/actions> |
| Velopack 配信 | <https://ferry.kagayoi.com/releases.win-x64.json> |

### SLO / SLI (将来検討)

- ペアリング成功率: 99% (目標)
- relay Worker 稼働率: 99.9% (目標)
- 自動更新成功率: 99% (目標)

---

## インシデント記録 (`incidents/template.md` を参照)

過去のインシデントは `docs/operations/incidents/` 配下に。各インシデントで:

1. 発生時刻 / 発覚時刻 / 復旧時刻
2. 影響範囲 (全ユーザー / 一部)
3. 根本原因
4. 復旧手順
5. 再発防止策

を記録する。
