# CF 移行時の認可とエンドポイント対応

> 履歴資料（[cf-only-migration.md](cf-only-migration.md) の詳細）。現行は [DESIGN.md](../../DESIGN.md) を参照。

## 認可

- **トークン**: PC は ECDSA P-256（IEEE P1363 raw）署名で `POST /auth/token` を叩く。Worker は署名と KV binding を検証し、`cfToken`（HS256、`sub = deviceId`、TTL 1h、鍵 `SESSION_HMAC_SECRET`）を返す。クライアントは decode せず Bearer に乗せるだけで、50 分で再取得する。
- **データ操作**: `/sig/*`・`/presence/*`・`/pairs/*`・`/inbox` は Bearer 必須。signaling と pairs は pairId `{a}_{b}` の当事者だけ。offer / answer / endpoint は自分の deviceId キーにだけ書ける（他人キーは 403）。presence の書込は `deviceId == sub` だけで、peer の読取は D1 の正式ペアに限る。
- **inbox WS**: upgrade 時に Bearer を検証する。1 DeviceDO あたり最大 4 接続。
- **ペアリング**: Bridge は長期鍵を持たないので、nonce の所有を認可の根拠にする。`/pair/create` で両 sid の nonce を D1 で検証し、1 本の条件付き UPDATE で claim に置き換えた batch だけが `pairs` 行を作って pairing push する。

## エンドポイント（ベース `https://watashiba.kagayoi.com`）

| C# | CF | 備考 |
|---|---|---|
| `SendSdpOfferAsync` / `TryReadOfferOnceAsync` | `POST` / `GET /sig/{pairId}/offer` | 着信検知は offer POST 時の inbox `knock` push が主経路。poll は 15s（WS 切断中 3s）の安全網 |
| `SendSdpAnswerAsync` / `WaitForAnswerAsync` | `/sig/{pairId}/answer` | |
| `SendEndpointAsync` / `WaitForEndpointAsync` | `/sig/{pairId}/endpoint` | server 側で sender を付けて From を検証 |
| probe 系 | `/sig/{pairId}/probe-offer(s)`、`probe-answer/{nonce}` | nonce 単位 |
| `CleanupSignalingDataAsync` | `DELETE /sig/{pairId}` | |
| presence 系 | `/presence/{deviceId}`、`/last-seen` | lastSeen は server 時刻。ETag で 304 |
| `RegisterSessionAsync` / `CheckSessionAsync` | `/pair/session`、`/pair/session/{sid}` | D1 sessions + nonces |
| Bridge `performPairing` | `POST /pair/create` | bearer なし。nonce 検証 |
| `SubmitPairingAsync`（コード貼付） | `POST /pair/link` | bearer 必須 |
| `StartWatchingPairing` | `GET /inbox`（WS） | 接続時に未読を flush（60s gate） |
| pairs 系 | `PUT` / `GET` / `DELETE /pairs/{pairId}` | 404 / 401 / 5xx を区別。unpair は inbox push も送る |
| `WebSocketRelayTransport` | `GET /ferry-relay`（Upgrade） | [relay-quota-policy.md](relay-quota-policy.md) |

PairDO は `createdAt` から 1h を過ぎたデータを消す。lazy cleanup が主で、alarm は補助にとどめる。
