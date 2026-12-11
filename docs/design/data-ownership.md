# データの所有と寿命

[DESIGN.md](../../DESIGN.md) の補足。データごとの正本・寿命と、認証鍵移行の境界をまとめる。

| データ | 正本 | 寿命と削除 |
| --- | --- | --- |
| deviceId、設定、ペア鍵 | 各 PC の `settings.json` / `peers.json` / `identity.key` | 一時ファイルからリネームして保存。読み込み不能な JSON は `.corrupt-*` へ分離 |
| deviceId と認証公開鍵の結合 | D1 `device_key_bindings` | 不可変。既存 KV は検証済み snapshot から移行し、移行中の未登録 ID は 503 で保留する |
| ペア関係 | D1 `pairs`、各 PC にローカル副本 | 明示 unpair まで永続。D1 の 404 で remote unpair を検出 |
| ペア通知 | D1 `pairing_outbox` / `pairing_generations`、DeviceDO | 元の作成時刻から 1 時間。宛先別に再送し、解除・再ペアの世代を保存・再生時にも照合する |
| ペアリング session / nonce | D1 | 1 時間で失効。読み時検証と日次 scheduled cleanup で除去 |
| signaling / probe | PairDO | 成功時の即時削除または 1 時間 alarm |
| presence / inbox | DeviceDO | presence は時刻の老化で offline 判定。未読キューは上限と TTL を持つ |
| relay quota | RelayQuotaDO | 入室前予約を settle または期限切れで確定。異常終了は予約全量を使用済みにする |
| 転送ファイル | 受信 PC | Cloudflare に保管しない。失敗した部分ファイルはクライアントが削除 |
| 配布物 | R2 `ferry-updates` | manifest 参照中と直近 2 version を保持 |

設定の空・途中切断・`null` JSON は破損として扱う。DeviceId は破損ファイルからの回収を先に試し、回収できない場合や退避に失敗した場合も設定と同じディレクトリの `device-id` の正常な副本から復元を試み、既存のペア関係を保つ。

## 認証鍵の移行

物理停止・drain を証明した移行と、承認済み snapshot をカットオフ正本とする論理フェンス移行を区別する。後者は KV writer のない D1 認証コードと新 `SESSION_HMAC_SECRET` を同じ Worker version に upload し、その version の配信 100% と旧 HMAC 拒否・新 HMAC 受理を確認した後、snapshot の全件比較と明示 ready を行う。

旧 isolate の物理 drain や KV 収束、既存 WebSocket・認可済み in-flight・発行済み nonce・optional relay の失効は主張しない。遅延した旧 writer の KV 更新は新 D1 に取り込まず、遅延発行された旧 HMAC token も新 version で拒否する。旧 KV は保持し、旧 writer / 旧 HMAC へ rollback しない。operator の取得元・承認・実 version / deployment・probe 証跡を保存する。実行手順は [relay README](../../infra/cloudflare/relay/README.md#論理フェンスでの切替) を参照する。
