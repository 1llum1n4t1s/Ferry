# 重要な不変条件

[DESIGN.md](../../DESIGN.md) の補足。変更時に崩してはならない条件をまとめる。

- 接続順序は TCP → UDP ホールパンチの 2 段とし、LAN 直結では STUN を使わない。両段が失敗したら接続失敗とし、リレー経由の転送へ落とさない。
- TCP / UDP の接続先は `PeerEndpointPolicy` を通し、loopback、multicast、既知の metadata endpoint へ接続しない。
- 同じ peer の接続確立中に送信操作が来ても、既存接続を cancel せず相乗りする。
- 接続状態は peer ごとの Session が正本である。単数の `State` / `ConnectedPeer` / `Route` から別 peer の Session へ書き戻さず、切断通知の要否も当該 Session の状態で決める。混ぜると、別の相手への接続操作が接続済みの相手を未接続にする。
- UDP の受信フラグメントは、個数だけでなくペイロード長も送信側の上限と照合し、超過分は ACK せず破棄する。相手が送る値だけで受信側のメモリ使用量が決まらないようにするため。
- PairDO の offer / answer / endpoint は sender ごとの key に書き、同時 offer の相互上書きを起こさない。
- Worker の台帳照合は `PAIR_LEDGER_MODE` に従う。現行値は `transition` で、`required` への反転は旧ペアの移行完了後に行う。
- 転送ペイロードは Worker を通さない。`/ferry-relay` WebSocket、RelayDO、RelayQuotaDO を再導入しない。
- PairSecret を持つペアは HMAC 相互認証 + AES-GCM 封筒を常時使う。公開鍵交換前の旧ペアだけが平文互換経路に残る。
- 認証鍵は D1 で最初に確定した値から変更しない。KV の結果を自動で正本へ取り込まず、移行の不確実さを鍵不一致の 401 に変換しない。切替条件と旧 writer への rollback 禁止は [data-ownership.md](data-ownership.md#認証鍵の移行) に従う。
- `FileMeta` の受信だけでディスクを変更せず、承認後も保存先外へのパスと既存ファイルの上書きを拒否する。
- Native AOT でリフレクション依存の JSON シリアライズを行わず、モデル追加時は対応する `JsonSerializerContext` を更新する。
- R2 配信では package を先に upload し、それを参照する `releases.*.json` を最後に upload する。
- 旧ドメイン `nephilim.jp` は 2026-12-06 に Cloudflare から削除済みで、旧ホスト（`ferry.nephilim.jp` / `relay.ferry.nephilim.jp`）を配信経路に戻さない。
