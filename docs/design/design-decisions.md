# 採用済み設計判断

[DESIGN.md](../../DESIGN.md) の補足。主要な判断の理由とトレードオフをまとめる。

| 判断 | 理由 | トレードオフ |
| --- | --- | --- |
| STUN を TCP 失敗後まで遅延する | LAN / IPv6 TCP 直結の速度とサーバー非依存性を優先する | TCP 失敗後に STUN 分の待ち時間が追加される |
| IP 候補を順次試行する | loser 側の接続を offer 側が accept する不整合を避ける | Happy Eyeballs 型の最短到達時間より遅い場合がある |
| Worker + DO + D1 にバックエンドを集約する | 自前 VPS / coturn / Firebase の運用境界と二重管理を撤去する（経緯は [cf-only-migration.md](cf-only-migration.md)） | Cloudflare 障害時は新規ペアリングとシグナリングが使えない |
| リレー経由の転送をやめ、TCP 直結と UDP ホールパンチの 2 段だけにする（2026-12-20。TURN、R2 ペイロード保管、BYO relay も持たない） | Cloudflare 枠の消費と運用負荷を避けるため。Worker はシグナリング・ペアリング・認証・台帳に専念し、転送ペイロードを通さない | symmetric NAT / CGNAT の環境では転送できない（両段失敗は接続失敗） |
| 転送ペイロードをサーバーへ永続化しない | プライバシー、保管コスト、データライフサイクルを PC 間に限定する | 中断転送はサーバーから部分再開できず、先頭から再送する |
| Native AOT を全配布対象で使う | 起動、単体配布、ランタイム依存の一貫性を得る | 反射依存 API と JSON 型情報に制約がある |
| Windows 署名を CI の別ジョブ（`release-local.ps1` + Sigilune）、macOS / Linux 配布を CI の既存ジョブで行う | Certum クラウド署名（TOTP の 30 秒窓）を 1 ジョブに閉じ、Apple 公証・クロスプラットフォーム build の条件と分離する | Windows ジョブは macOS / Linux の R2 配信後に承認待ちなしで続けて走り、失敗時の再送はローカルの `-UploadOnly` か再実行で行う |
