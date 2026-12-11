# 重要な不変条件

[DESIGN.md](../../DESIGN.md) の補足。変更時に崩してはならない条件をまとめる。

- 接続順序は TCP → UDP → relay とし、LAN 直結では STUN も relay も使わない。
- TCP / UDP の接続先は `PeerEndpointPolicy` を通し、loopback、multicast、既知の metadata endpoint へ接続しない。
- 同じ peer の接続確立中に送信操作が来ても、既存接続を cancel せず相乗りする。
- PairDO の offer / answer / endpoint は sender ごとの key に書き、同時 offer の相互上書きを起こさない。
- 現行クライアントは fresh な cfToken の取得に失敗したら relay に入らない。Worker の現行値は `RELAY_AUTH_MODE=optional` / `PAIR_LEDGER_MODE=transition` で、旧版は小さい legacy quota のみ使える。invalid bearer は legacy へ降格しない。
- RelayDO は RelayQuotaDO の lease を入室前に得る。breaker、quota、binding の設定不備で fail closed する。
- PairSecret を持つペアは HMAC 相互認証 + AES-GCM 封筒を常時使う。公開鍵交換前の旧ペアだけが平文互換経路に残る。
- 認証鍵は D1 で最初に確定した値から変更しない。KV の結果を自動で正本へ取り込まず、移行の不確実さを鍵不一致の 401 に変換しない。切替条件と旧 writer への rollback 禁止は [data-ownership.md](data-ownership.md#認証鍵の移行) に従う。
- `FileMeta` の受信だけでディスクを変更せず、承認後も保存先外へのパスと既存ファイルの上書きを拒否する。
- Native AOT でリフレクション依存の JSON シリアライズを行わず、モデル追加時は対応する `JsonSerializerContext` を更新する。
- R2 配信では package を先に upload し、それを参照する `releases.*.json` を最後に upload する。
- 旧ドメイン `nephilim.jp` は 2026-12-06 に Cloudflare から削除済みで、旧ホスト（`ferry.nephilim.jp` / `relay.ferry.nephilim.jp`）を配信経路に戻さない。
