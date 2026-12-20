# Ferry バックエンド (Cloudflare Workers + Durable Objects)

端末間の直接接続を支えるシグナリング・ペアリング・inbox・presence を提供する Worker（Worker 名 `ferry-relay`）。
ファイルのデータは Cloudflare を経由しない。かつて提供していた WebSocket リレー転送
（`/ferry-relay`、RelayDO、RelayQuotaDO、quota 予約）は撤去済みで、`/ferry-relay` は 404 を返す。

- **提供する経路**: `/sig/*`（シグナリング）、`/pair/*` `/pairs/*`（ペアリング・台帳）、`/inbox`（通知 WebSocket）、
  `/presence/*`、`/auth/token`、`/health`、静的アセット（Bridge QR ページ）
- **ランタイム**: Cloudflare Workers + Durable Objects（PairDO・DeviceDO）+ D1（ペア台帳）+ KV（鍵 binding の旧データ）
- **料金・課金**: 契約プラン・実使用・含有枠に依存するため、固定額や無料枠への適合はここで断言しない。
  inbox の DeviceDO は Cloudflare 公式の [WebSocket Hibernation](https://developers.cloudflare.com/durable-objects/best-practices/websockets/)
  を使う。[Durable Objects の料金仕様](https://developers.cloudflare.com/durable-objects/platform/pricing/) も参照する。

## 初回セットアップ (ゆろさん側)

1. **Workers Paid プラン契約** (RealTimeTranslator 用契約と共用)

2. **依存をインストール** (初回のみ)

   ```powershell
   cd infra/cloudflare/relay
   bun --no-env-file --no-install --bun run bun install --frozen-lockfile --no-save --network-concurrency=4
   ```

3. **wrangler にログイン**

   ```powershell
   node ./node_modules/wrangler/bin/wrangler.js login
   # ブラウザで Cloudflare アカウントを選択して認可
   ```

4. **pairId ハッシュ用 SALT を登録**

   ```powershell
   node ./node_modules/wrangler/bin/wrangler.js secret put SALT
   # 入力プロンプトに長めの任意文字列 (32文字以上推奨) を貼り付ける。
   # 一度設定すれば以降のデプロイでも保持される。
   ```

   `SESSION_HMAC_SECRET`（cfToken の署名鍵）も必須で、未設定だと `/health` が 503
   （`failed:["SESSION_HMAC_SECRET"]`）になる。`secret put` で単独登録せず、値を含む非公開 JSON を
   `-SecretsFile` でコードと同じ version に upload する
   （[runbook の手順](../../../docs/operations/runbook.md#session_hmac_secretcftoken-の署名鍵)、[論理フェンスでの切替](#論理フェンスでの切替)）。

   D1（`ferry_ledger`）と KV（`DEVICE_KEY_BINDING`）は `wrangler.toml` に既存の ID が設定済み。
   アカウントを作り直す場合の作成手順は `wrangler.toml` のコメントに、
   スキーマ適用（デプロイでは適用されない）は
   [runbook](../../../docs/operations/runbook.md#d1-スキーマの適用と-rollback) にある。

5. **デプロイ**

   PowerShell 7 を使い、公開用 API token と account ID を環境変数へ設定します。
   `wrangler login` の OAuth は native 公開スクリプトでは使いません。
   token には Workers Scripts Edit と、対象 zone の Zone Read / Workers Routes Edit を
   付与してください。既存 D1 / KV binding の接続先は config の ID を使います。
   secret 管理は上の手順を使えます。

   ```powershell
   $env:CLOUDFLARE_API_TOKEN = '<公開用 API token>'
   $env:CLOUDFLARE_ACCOUNT_ID = '<Cloudflare account ID>'
   pwsh -NoProfile -File scripts/Deploy-CloudflareWorker.ps1 -ConfigPath wrangler.toml
   ```

   初回は `watashiba.kagayoi.com` の Custom Domain 紐付けが Cloudflare Dashboard 側でも必要な場合がある。
   - Dashboard → Workers & Pages → ferry-relay → Settings → Triggers → Custom Domains → `watashiba.kagayoi.com` を Add
   - DNS は Cloudflare が自動で `kagayoi.com` Zone に AAAA / CNAME を貼る

6. **疎通確認**

   ```powershell
   curl https://watashiba.kagayoi.com/health
   # → OK が返れば疎通完了
   ```

### リレー転送の撤去と DO migration

`wrangler.toml` の migration `v5` が `RelayDO` と `RelayQuotaDO` を `deleted_classes` で削除する
（v1〜v4 は履歴として変更しない）。デプロイすると両クラスの Durable Object 保存データ（room 状態・quota 集計）は
失われ、元に戻せない。旧版 Worker へ `wrangler rollback` しても削除済みクラスは復元されないため、
リレー転送を復活させる場合は新しい migration でクラスを作り直す。
`scripts/Deploy-CloudflareWorker.ps1` は外部サービスを書き換える操作なので、この runbook から自動実行せず、
ユーザーの明示依頼がある場合だけ実行すること。

## 開発

### 認証鍵の移行

`device_key_bindings` が deviceId と認証公開鍵の強整合な正本となる。KV の既存値は保持するが、
positive / negative のどちらも初回登録・自動移行の根拠にはしない。`auth_key_migration` の初期状態は
`importing` で、D1 へ import 済みの鍵だけを認証する。未移行 ID・D1 障害・状態欠損は 503
`AUTH_BINDING_UNAVAILABLE`、確定 D1 鍵との差分だけが従来の 401 `DEVICE_PUBKEY_MISMATCH` になる。
schema の再適用で `ready` や既存鍵を戻さない。

切替は保守時間中に operator が取得元・承認者・全件性・カットオフを確認した immutable snapshot を用いる。
物理停止・drain を実際に確認した `--writers-frozen` と、下記の論理フェンスを確認した
`--legacy-writers-fenced` は排他的である。KV scan の一致、固定待機時間、再読込だけで完了と判断しない。
writer freeze / fence と snapshot の取得・承認はこの CLI が代行しない。新正本の稼働後に旧 KV writer 版へ
rollback してはならない。remote schema / import / deploy は別途明示した運用操作として行う。

入力は UTF-8 JSON の `{"bindings":[{"deviceId":"32桁の小文字hex","pubKeySpki":"既存の公開鍵文字列"}]}`。
秘密鍵は含めない。承認済みファイルの raw SHA-256 と件数を別入力し、全件 D1 比較・競合0を確認する。
既存鍵と違う import は全 INSERT を失敗させ、上書きしない。

```powershell
# Bun は package.json の packageManager の版を使う。既定は --local。作業先は絶対パスで指定する。
bun scripts/import-key-snapshot.mjs --input <snapshot.json> --sha256 <承認済SHA256> --count <件数> --persist-to <作業領域の絶対パス> --writers-frozen --snapshot-approved --snapshot-provenance <取得元・承認者・カットオフ説明>
# 同じ固定入力を検証し、最後に ready を明示する場合だけ --activate を付ける。
# 本番運用では --persist-to の代わりに --remote --work-dir <SQL作業領域の絶対パス> を明示する。
```

`--activate` がない限り新規 ID は解禁しない。ready 後は一度確定した鍵を変更せず、新規同時登録の
敗者へ cfToken を発行しない。SQL 作業ファイルは公開鍵を含み、指定した作業領域へ保持する。

#### 論理フェンスでの切替

既存 writer の物理 drain が証明できない場合に、物理停止済みとは宣言しない。operator が承認した
カットオフ snapshot を正本に選び、KV writer を含まない D1 認証コードと新しい `SESSION_HMAC_SECRET`
を **同じ Worker version** に含める。Cloudflare 公式の [コードと secrets の同時 upload](https://developers.cloudflare.com/workers/configuration/secrets/)
に従い `pwsh -NoProfile -File scripts/Deploy-CloudflareWorker.ps1 -ConfigPath wrangler.toml -SecretsFile <非公開JSON>` を行う。secret を単独で先行変更しない。
JSON は secret 値を含むため証跡へ転載しない。

実 deployment / version ID とその version の traffic 100% を確認し、同じ認可経路
`GET /pairs/{canonicalPairId}` を同一当事者 ID の有効期限内診断 token で検査する。
旧 HMAC token は 401 `BAD_TOKEN`、新 HMAC token は既存 pair の 200、又は未存在 pair の
404 `NOT_FOUND` を要求する。import 前の `/auth/token` は 503 になり得るため受理確認の代用にしない。
診断 token は operator がそれぞれの HMAC で作成し、token 自体を記録しない。新 HMAC の診断 token の
受理は D1 鍵 import 済みを意味しない。100% と probe 確認の後、全件 import・比較・明示 activate を行う。

次の非秘密 JSON を `--fence-evidence <絶対パス>` で渡し、`--fence-version <実version UUID>` を明示する。
これは operator の観測証跡の検査であり、CLI が Cloudflare を問い合わせて証明するものではない。

```json
{
  "schemaVersion": 1,
  "worker": "ferry-relay",
  "versionId": "実Worker version UUID",
  "deploymentId": "実deployment UUID",
  "trafficPercent": 100,
  "snapshotSha256": "承認済raw SHA256",
  "noKvWriter": true,
  "d1KeyAuthority": true,
  "hmacRotated": true,
  "observedAt": "観測UTC ISO日時",
  "probe": {
    "host": "watashiba.kagayoi.com",
    "method": "GET",
    "path": "/pairs/小さい32hex_大きい32hex",
    "oldHmacStatus": 401,
    "oldHmacCode": "BAD_TOKEN",
    "newHmacStatus": 404,
    "newHmacCode": "NOT_FOUND"
  }
}
```

```powershell
bun scripts/import-key-snapshot.mjs --input <snapshot.json> --sha256 <SHA256> --count <件数> --remote --work-dir <絶対パス> --legacy-writers-fenced --fence-version <実version UUID> --fence-evidence <非秘密JSON> --snapshot-approved --snapshot-provenance <取得元・承認者・カットオフ説明> --activate
```

CLI は snapshot SHA / 件数 / 承認・provenance・フェンス証跡を作業領域の receipt JSON に保存する。
2026-11-01 の承認済み候補は 10 鍵、raw SHA256
`aeadbfff25404b3a847a14a7a7757ee39aa7d45f2caa71a0d905502494e895aa` をカットオフ正本とする。
これは KV の収束や全旧 isolate の物理 drain の証明ではない。旧実行が遅れて KV に書いても
新 D1 正本には反映せず、遅れて発行した旧 HMAC token も新 version では拒否される。旧 KV は保持し、
旧 HMAC や旧 KV writer への rollback はしない。このフェンスの対象は新 D1 鍵正本と新 version の
HMAC 認可であり、既存 WebSocket、認可済みの in-flight 処理、発行済み pairing nonce、token を
要求しない経路の取り消しを保証しない。snapshot 以降の KV 値を自動 import しない。

### ペア成立通知の再送

create / link は nonce claim、正式 pairs、配送世代、固定 payload の両宛先 outbox を同じ D1 transaction
へ保存する。DeviceDO の durable inbox 受理後だけその event / 宛先行を削除し、一時障害は確定済み
ペアを取り消さない。再送で `createdAt` / 1時間 TTL を延長せず、at-least-once（重複し得る）で配る。

既存の日次一時データ清掃を保ち、毎分 cron では due index から最大50宛先だけを処理する。
失敗は30秒から最大5分まで backoff し、本人の inbox 接続前にもその宛先を drain する。
空でも毎日1,440回の indexed D1 read が増える。全 DeviceDO の列挙・起動は行わない。

unpair は両宛先の outbox を同じ transaction で取消し、永続 revision / tombstone を進める。
DeviceDO は受理・保存・再接続 flush 時に正本の最新世代を確認し、受理済み新世代から旧世代へ戻らない。
遅延した旧 pair / unpair は新しい成立を上書きしない。分散操作の瞬時の全体線形化や、旧クライアントの
watch 開始前の古いイベントまで無期限に復元する保証は追加しない。

実 workerd / D1 / WebSocket のローカル回帰は、既存 wrangler の Miniflare / esbuild を使う。

```powershell
bun tests/workerd-regressions.mjs --work-dir <新規の検証作業領域の絶対パス>
```

```powershell
# ローカル実行 (DO は memory mode、本番と微妙に挙動が違う点に注意)
bun --no-env-file --no-install run dev

# ログをリアルタイム監視 (デプロイ後)
bun --no-env-file --no-install run tail
```

Wranglerのdev・tail・認証操作はSDK互換性のためNode.jsで実行する。`bun run dev` / `bun run tail` も内部でNode.jsを使うため、Node.jsを用意し、外側の起動に `--bun` を付けない。

`wrangler dev` の DO はメモリモードで本物の Durable Object とは挙動が違うため、Hibernation 周りの確認は必ず一度デプロイして確認すること。

## ロールバック

- **Workers 緊急停止**: Dashboard → Workers & Pages → ferry-relay → ⋯ → Disable
- **コードロールバック**: v5 の適用前は `wrangler rollback` (直前のデプロイに戻す) または `git revert` してから `pwsh -NoProfile -File scripts/Deploy-CloudflareWorker.ps1 -ConfigPath wrangler.toml`

## プロトコル仕様

Worker は次の経路だけを受け付け、それ以外は 404 を返す（撤去済みの `/ferry-relay` を含む）。

| 経路 | 役割 | 認可 |
|---|---|---|
| `/sig/*` | offer / answer / endpoint / probe の交換（PairDO、pairId ハッシュ keyed） | 本人 Bearer + pairId 当事者 |
| `/pair/create` `/pair/session` `/pair/link` `/pairs/*` | ペアリングと D1 台帳 | Bearer、または pairing nonce の所有（経路ごと） |
| `/inbox` | ペア成立通知などの WebSocket push（DeviceDO） | 本人 Bearer |
| `/presence/*` | presence の更新・取得（DeviceDO） | 書込は本人 Bearer、取得は正式ペア当事者 |
| `/auth/token` | 端末鍵の署名から cfToken（HMAC bearer）を発行 | 端末鍵署名 |
| `/health` | 設定と binding の readiness | なし |

DO ID は `SHA-256(識別子 + "\|" + SALT)` の hex で計算する。pairId は `{32hex}_{32hex}`（C# `Util.PairId.Generate` と一致）。

### ペア台帳モード

`PAIR_LEDGER_MODE`（`transition` / `required`、未設定は `transition`）が、D1 `pairs` に未登録の認証済みペアの
扱いを決める。不正な値は降格せず 503 `PAIR_LEDGER_MISCONFIGURED` を返し、`/health` も 503 になる。

`/inbox` は本人 Bearer に加えて device 別の接続レート制限と DeviceDO あたり最大 4 WebSocket を適用する。
`sessions` / `pairing_nonces` は 1 時間で失効し、日次 scheduled handler が期限切れ行だけを D1 から一括削除する。
公開 `/health` は設定と binding の readiness だけを確認し、呼び出しごとの D1/KV subrequest は発行しない。

Cloudflare 経由のデータ転送（WebSocket リレー・R2 ペイロード保管・TURN・BYO relay）は提供しない。
アプリ更新配信に既存利用している R2 とは別の話である。

## なぜハッシュ化が必要か

`idFromName(pairId)` に生 pairId を渡すと、ログや CDP 等で pairId が漏れた瞬間に任意の第三者が同じ DO インスタンスに到達できる。SALT 付き SHA-256 でハッシュ化することで、Worker 側コードを読めない攻撃者は同じ DO ID を計算できない。SALT は Workers Secrets で管理し、ソースコードには出さない。
