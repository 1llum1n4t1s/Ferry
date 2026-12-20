# 追加の回帰検証

[AGENTS.md](../../AGENTS.md) の補足。PR CI に含まれない検証を、どの変更で実行するかをまとめる。

`Ferry.StartupSmoke` はソリューションと PR CI の対象外なので、起動時表示・言語・設定復旧・受信承認/中断・受信結果 ACK・フォルダ送信バッチ・UDP 送信枠を変更した場合は[実ウィンドウの回帰検証](build-and-test.md)を別途実行し、`result.json` と PNG を保存する。対象ケースと検証範囲は [検証プロジェクトの README](../../tests/Ferry.StartupSmoke/README.md) を参照する。PNG は Avalonia の描画結果であり OS の合成結果ではないため、macOS の表示不具合は macOS 上で配布アプリの実起動と Dock 復帰も確認する。Bridge を変更した場合は relay の検証に加え、端末名に `%` や URL エンコードに見える文字列を含む QR の読み取りを確認する。

relay の認証鍵移行・ペア通知 outbox・DeviceDO の通知保存/再生を変更した場合は、型チェックと単体テストに加え、`infra/cloudflare/relay/` で `bun tests/workerd-regressions.mjs --work-dir <新規の検証作業領域の絶対パス>` を実行する。実 workerd / D1 / WebSocket の検証範囲と鍵移行手順は [relay README](../../infra/cloudflare/relay/README.md#開発) を参照する。
