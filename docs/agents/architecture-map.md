# アーキテクチャ文書の読む節

[AGENTS.md](../../AGENTS.md) の補足。触る領域ごとに、[references/architecture.md](../../references/architecture.md) で読む節を示す。

| 触る対象 | 読む節 |
| --- | --- |
| 全体像、プロジェクト構成 | 全体構造 |
| 画面、ViewModel、サービス登録 | Avalonia UI ネイティブ + MVVM サービス層 |
| 接続の確立（TCP → UDP ホールパンチ）、着信検知 | 接続フロー（TCP → UDP の 2 段）/ 着信検知（接続ノック）と CF 使用量 |
| ペアリング、宛先リスト、オンライン検出 | ペアリングフロー / 宛先リスト / プレゼンス監視 |
| relay Worker、Cloudflare 側 | Cloudflare バックエンド構造（relay Worker） |
| ファイル転送の中身、承認まわり | 転送プロトコル / 承認プロトコル (v1〜v8 で大改修) |
| 転送 UI、接続短縮 | 転送 UI / 操作と接続短縮 |
| 多言語リソース | ローカライズ（18 言語） |
| AOT でのリフレクション、trim 警告 | Native AOT 制約 |
| Win / mac / Linux の差分 | プラットフォーム差の吸収 |
| 自動更新、CI/CD | 自動更新と配信（CI/CD） |
| テスト、ログ出力 | テスト / ログとデバッグ |
