---
name: run-ferry
description: Ferry（Avalonia のファイル転送アプリ）のビルド、起動、実行、操作、ペアリング画面（QR コード）の画面確認、スクリーンショット、動作確認、テストを行うときに使う。
---

`.claude/skills/run-ferry/driver.cs` が実際の `MainWindow` を Avalonia.Headless で描画して操作する。画面にウィンドウを出さない。
`Ferry.exe` は起動しない。本体は起動した時点で本番の relay へ端末を登録し、接続先は定数で変えられないため。接続はスタブ（`tests/Ferry.StartupSmoke`）で代替する。
コマンドはすべてリポジトリ直下の pwsh で実行する。必要なもの: `global.json` の .NET SDK。

## ビルド

```powershell
dotnet restore src/Ferry/Ferry.csproj --locked-mode
dotnet build src/Ferry/Ferry.csproj --no-restore
```

## ペアリング画面を出して、ペア成立まで進める

```powershell
$d = '.claude/skills/run-ferry/driver.cs'
$w = "$env:TEMP\run-skills\Ferry"
if (Test-Path $w) { Remove-Item -LiteralPath $w -Recurse -Force }
dotnet run $d -- click ペアリング先追加 list shot "$w\qr.png" wait 4000 list shot "$w\paired.png"
```

1 回目の `list` に QR コードの案内とペアリングコードが出て、約 3 秒後にスタブがペアを成立させ、2 回目に `スタブPC` が出れば成功。画像は開いて確かめる。QR の宛先は本番の URL なので読み取らない。

| 手順 | 内容 |
|---|---|
| `click <名前>` | 見えているボタンをクリック |
| `list` | 見えているボタンと文字 |
| `shot <png>` | ウィンドウを描画して保存 |
| `wait <ミリ秒>` | 待つ |

手順は 1 回の実行に順に並べる。ほかの操作は `driver.cs` の `switch` に足す。

## テスト

```powershell
dotnet test tests/Ferry.Tests/Ferry.Tests.csproj --filter "FullyQualifiedName~FileChunkerTests"
```

## 注意

- 実際の通信、転送、トレイ、OS のウィンドウ装飾はこの方法では確かめられない。
- `tests/Ferry.StartupSmoke` の実ウィンドウ検証は画面にウィンドウを出す。
