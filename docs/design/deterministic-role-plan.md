# D-005: 同時接続時の role 決定論化の計画

> [rere-deferred-implementation-plan.md](rere-deferred-implementation-plan.md) から分離。

## 現状（2026-06）

deviceId の序列による deferral は、相手の新しい offer を **1 回だけ** peek して、見えたら譲る方式だった。これには TOCTOU があり、両者がほぼ同時に接続すると両方が offerer になる。その結果 15s の空振りフォールバックが走り、体感で 15〜30s 遅れ、最悪の場合は再び衝突する。

## 手順

1. peek と鮮度のヒューリスティクスをやめ、`CompareOrdinal(_deviceId, peerId) < 0` の側を常に offerer、もう一方を常に answerer に固定する。
2. answerer は自分の offer を書かず、相手の offer ノード（`offers/{deviceId}`、per-sender）を poll して answer を返す。
3. `WaitForListenerConnectedAsync` の 15s フォールバックをなくすか縮める。`RoleDeferFreshnessMs` / `RoleDeferListenTimeout` は不要になる。

## リスク（高）

接続確立の中核を変える。バグがあると両者が answerer になって止まるなど、ユーザーが接続できなくなる。role の固定は両端で一貫している必要があるので、フラグでの段階導入は難しい。

## 検証（実機必須）

2 台で接続ボタンの同時押しを何度も繰り返し、次を確かめる。

- 両者 offerer からのフォールバックが起きない
- cross-NAT で接続が確立する
- 片側だけが接続しても成立する
