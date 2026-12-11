# 採用済み設計判断

[DESIGN.md](../../DESIGN.md) の補足。主要な判断の理由とトレードオフをまとめる。

| 判断 | 理由 | トレードオフ |
| --- | --- | --- |
| STUN を TCP 失敗後まで遅延する | LAN / IPv6 TCP 直結の速度とサーバー非依存性を優先する | TCP 失敗後に STUN 分の待ち時間が追加される |
| IP 候補を順次試行する | loser 側の接続を offer 側が accept する不整合を避ける | Happy Eyeballs 型の最短到達時間より遅い場合がある |
| Worker + DO + D1 にバックエンドを集約する | 自前 VPS / coturn / Firebase の運用境界と二重管理を撤去する（経緯は [cf-only-migration.md](cf-only-migration.md)） | Cloudflare 障害時は新規ペアリング、シグナリング、relay が使えない |
| RelayQuotaDO を global coordinator にする | 入室ごとの判定を強整合に予約し、同時超過と運営費の青天井を防ぐ | 予約経路が 1 つの協調点に集約するため、障害時は relay を fail closed する |
| relay 認証を optional / transition で運用する | Bearer を送らない出荷済み旧版のリレーを即時切断しない | legacy 経路を残すかわりに、専用の小さい quota と IP rate limit を必要とする |
| TURN、R2 ペイロード保管、BYO relay を持たない | 現行の P2P-first + 有界 relay でコンポーネント数と運用負荷を抑える | symmetric NAT 等では Cloudflare relay が唯一の最終経路になる |
| 転送ペイロードをサーバーへ永続化しない | プライバシー、保管コスト、データライフサイクルを PC 間に限定する | 中断転送はサーバーから部分再開できず、先頭から再送する |
| Native AOT を全配布対象で使う | 起動、単体配布、ランタイム依存の一貫性を得る | 反射依存 API と JSON 型情報に制約がある |
| Windows 署名を CI の別ジョブ（`release-local.ps1` + Sigilune）、macOS / Linux 配布を CI の既存ジョブで行う | Certum クラウド署名（TOTP の 30 秒窓）を 1 ジョブに閉じ、Apple 公証・クロスプラットフォーム build の条件と分離する | Windows ジョブは macOS / Linux の R2 配信後に承認待ちなしで続けて走り、失敗時の再送はローカルの `-UploadOnly` か再実行で行う |
