# D-004 UDP 信頼性レイヤー

> [rere-deferred-implementation-plan.md](rere-deferred-implementation-plan.md) から分離。転送経路の流量制御の課題。D-003（リレー DO backpressure）は、リレー転送を 2026-12-20 に撤去したため対象外になった。

## D-004: UDP 信頼性 → QUIC

`UdpHolePunchTransport` は TCP 相当の処理を自前で書いている。輻輳制御がなく、RTO は 300ms 固定（RTT 推定なし）、窓は 128（約 150KB）で固定。このため高 RTT・高損失の回線では再送が多すぎて自分で輻輳を起こし、帯域遅延積の大きい回線では窓が足りない。

- **本命**: ホールパンチで開けた穴の上に `System.Net.Quic`（MsQuic）を載せ、信頼性・輻輳・フロー制御を任せる。先に確かめること: Native AOT で MsQuic がトリミングしても安全か、ホールパンチ済みのソケットを QUIC に渡せるか。
- **暫定（低リスク）**: RTO を SRTT + RTTVAR による推定に置き換え、窓を BDP に連動させ、最小限の AIMD を入れる。変更は自前のレイヤー内に閉じるが、再送の挙動が変わるので高損失回線での実機検証が要る。
