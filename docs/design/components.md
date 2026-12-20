# 主要コンポーネント

[DESIGN.md](../../DESIGN.md) の補足。各コンポーネントの責務と境界をまとめる。

| コンポーネント | 責務 | 境界 |
| --- | --- | --- |
| `src/Ferry/` | .NET 11 / Avalonia の UI、ペア管理、接続確立、暗号ハンドシェイク、転送、自動更新 | 利用者のローカルデータと OS 資源を所有し、Cloudflare とは認証済み API / WebSocket で接続する |
| `ConnectionService` | TCP 待受、STUN / UDP、relay への 3 段フォールバックと peer 単位の接続状態 | トランスポートの差を `ITransport` のストリームに畳み込む |
| `TransferService` | 承認、64 KiB チャンク、フロー制御、SHA-256 整合性検証、キャンセル | 保存先の確定とファイル作成は受信承認後だけに行う |
| `CloudflareSignaling` / `CfTokenProvider` | Worker API、inbox WebSocket、cfToken の取得・更新 | HTTP 詳細とデバイス認証をサービス層から分離する |
| relay Worker | 認証、ペアリング、シグナリング、プレゼンス、inbox、relay、Bridge 静的ページ | `watashiba.kagayoi.com` の公開境界。ファイル本体を永続保管しない |
| `PairDO` | pairId ごとの offer / answer / endpoint / probe 一時状態 | sender ごとの key と alarm による失効を強制する |
| `DeviceDO` | presence、inbox WebSocket、未読通知キュー | deviceId ごとの状態。接続ノックは永続化しない |
| `RelayDO` | 2 peer 間の binary WebSocket フレーム中継 | Hibernation を使い、平文テキストフレームと上限超過を拒否する |
| `RelayQuotaDO` | relay の月次・セッション quota、同時 room、idle、breaker の強整合予約 | `QUOTA` binding の global coordinator。入室前に lease を確定する |
| D1 `ferry_ledger` | 認証鍵、ペア台帳、通知 outbox、session / nonce | 認証鍵は不可変の正本。ペア通知は成立と同じトランザクションに保存し、1 時間の配送期限を持つ |
| R2 `ferry-updates` | 署名済み配布物と Velopack manifest の公開 | アプリ更新用。relay ペイロード保管には使わない |

UI は AXAML + MVVM で構成し、`App.axaml.cs` がサービスを手動で組み立てる。DI コンテナは使用しない。Windows x64 / ARM64、macOS Apple Silicon、Linux x64 / ARM64 を Native AOT で配布する。

保存された言語は初回ウィンドウ生成前に適用し、書字方向は共通ウィンドウスタイルから後発の画面にも反映する。保存サイズ・位置・最大化状態は初回表示前に復元する一方、起動時最小化はネイティブ表示処理との競合を避けるため初回 `OnOpened` 後の idle ディスパッチで一度だけ適用する。トレイや Dock からの復帰では起動時状態を再適用しない。OS ごとの表示差は [`references/architecture.md`](../../references/architecture.md) の「プラットフォーム差の吸収」を参照する。

確認・ID 喪失・再起動案内のダイアログは `DialogChrome` に背景・タイトルバー・操作ボタンの枠を集約する。閉じるボタンは結果を設定せずに閉じるため、確認は未選択（null）、ID 喪失は「後で」と同じ扱いになる。アクリルが効かない環境（透過効果 OFF・RDP・非対応）では、文字を読めるように不透明の地色へ切り替える。更新ダイアログは `VelopackUpdateDialog.Avalonia` が提供する。

自動起動の OS 登録は `AutoStartManager` が担う。Windows では Velopack のアンインストールフックで登録を解除し、削除済みの実行ファイルを指す Run 値を残さない。フックには時間制限があるため軽い同期処理に限り、解除の失敗でアンインストールを止めない。
