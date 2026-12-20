# Ferry

QR コードまたはワンタイムコードでペアリングし、TCP 直接接続 / UDP ホールパンチで PC 間のファイルを P2P 転送するデスクトップアプリケーション。

## ダウンロード

**Setup インストーラと AppImage は最新版**を指す固定 URL からダウンロードできます。起動後の更新通知と手動確認については、下の「更新」を参照してください。

### Windows

| アーキテクチャ | 形式 | ダウンロード |
|---|---|---|
| x64 (Intel/AMD) | インストーラ | <https://ferry.kagayoi.com/Ferry-win-x64-Setup.exe> |
| x64 (Intel/AMD) | Portable zip | <https://ferry.kagayoi.com/Ferry-win-x64-Portable.zip> |
| ARM64 (Surface Pro X 等) | インストーラ | <https://ferry.kagayoi.com/Ferry-win-arm64-Setup.exe> |
| ARM64 | Portable zip | <https://ferry.kagayoi.com/Ferry-win-arm64-Portable.zip> |

### macOS

| アーキテクチャ | 形式 | ダウンロード |
|---|---|---|
| Apple Silicon (M1/M2/M3) | インストーラ pkg | <https://ferry.kagayoi.com/Ferry-osx-arm64-Setup.pkg> |

### Linux

| アーキテクチャ | 形式 | ダウンロード |
|---|---|---|
| x64 | AppImage | <https://ferry.kagayoi.com/Ferry-linux-x64.AppImage> |
| ARM64 | AppImage | <https://ferry.kagayoi.com/Ferry-linux-arm64.AppImage> |
| x64 (Debian/Ubuntu) | .deb | <https://ferry.kagayoi.com/ferry_1.0.87-1_amd64.deb> |
| ARM64 (Debian/Ubuntu) | .deb | <https://ferry.kagayoi.com/ferry_1.0.87-1_arm64.deb> |
| x86_64 (RHEL/Fedora) | .rpm | <https://ferry.kagayoi.com/ferry-1.0.87-1.x86_64.rpm> |
| aarch64 (RHEL/Fedora) | .rpm | <https://ferry.kagayoi.com/ferry-1.0.87-1.aarch64.rpm> |

> 💡 .deb / .rpm は **バージョン入りファイル名** で配信されます。最新バージョン番号は [`releases.linux-x64.json`](https://ferry.kagayoi.com/releases.linux-x64.json) などの manifest を参照してください。

### 更新

起動時に更新を確認し、新しいバージョンがあればダイアログで通知します。更新はダイアログから適用できます。転送中は自動確認をスキップします。設定画面またはトレイメニューから手動確認もできます。

## 使い方

1. **2 台の PC でそれぞれ Ferry を起動**し、「ペアリング追加」を選択
2. 次のどちらかでペアリング
   - **スマートフォンを使う場合**: PC-A の QR を読み取り、開いた Bridge ページ (`https://watashiba.kagayoi.com`) 内のカメラで PC-B の QR を読み取る
   - **スマートフォンを使わない場合**: 一方の PC に表示されたワンタイムのペアリングコードをコピーし、もう一方の PC の「相手のペアリングコード」欄へ貼り付けて実行する（旧版とのペアリングには QR コードを使用）
3. 両 PC のペアリング完了後、ピア一覧から相手を選んでファイル / フォルダをドラッグ & ドロップで送信（検索・ソート・ピン留めで一覧を整理可能）
4. PC 再起動後も保存済みペア一覧から再接続できます

受信側はファイルを承認してから保存します。設定で保存先やファイルの自動承認を変更できます。拒否・キャンセル・切断した受信の部分ファイルは削除されます。

対応するバージョン同士では、受信側でファイルの整合性を確認した後に送信完了を表示します。「受信結果を確認できません」と表示された場合、相手側には保存済みの可能性があります。自動再送は行わないため、再送する前に相手の保存先を確認してください。

### 転送できないネットワーク

ファイルは常に 2 台の PC 間で直接送り、サーバーは中継しません。両方の PC が対称型 NAT や CGNAT（モバイル回線など）の内側にある場合は、接続できず転送に失敗することがあります。同じ LAN に接続すると直接接続しやすくなります。

### 起動と表示の設定

設定画面で言語・テーマ・ログイン時の自動起動・起動時の最小化を変更できます。Windows/Linux で「最小化時にトレイに格納」を有効にした場合はトレイから復帰し、macOS では Dock から復帰します。復帰時に起動時最小化は繰り返しません。

## 開発者向け

| 知りたいこと | ドキュメント |
|---|---|
| ビルド・テスト・CI・リリース手順 | [`CONTRIBUTING.md`](CONTRIBUTING.md) |
| システムの目的・責務境界・不変条件・設計判断 | [`DESIGN.md`](DESIGN.md) |
| 接続フロー・Cloudflare 構成・転送プロトコルの実装詳細 | [`references/architecture.md`](references/architecture.md) |
| コーディングエージェントの作業規約・必須検証 | [`AGENTS.md`](AGENTS.md) |
| 障害切り分け | [`docs/operations/runbook.md`](docs/operations/runbook.md) |

## ライセンス

Private
