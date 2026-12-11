# Firebase Custom Token の発行とクライアント認証（履歴）

> [firebase-auth-pair-ssot.md](firebase-auth-pair-ssot.md) の詳細。Firebase は撤去済み。

## `/auth/token`（PC 用）

リクエストは `{ deviceId, pubKeySpki, ts, sig }`。`sig` は `"ferry-auth-v1|" + deviceId + "|" + pubKeySpki + "|" + ts` に対する ECDSA-SHA256 署名（P1363 raw 64 byte）。

Worker は次の順に検証する。

1. deviceId が 32 hex でない → 400 `INVALID_DEVICE_ID`
2. ts が ±60s を外れる → 400 `CLOCK_SKEW`（応答に `serverTime` を含める）
3. Web Crypto で署名を検証する
4. KV `device-pubkey:{deviceId}` を照合する。未登録なら保存し、不一致なら 401 `DEVICE_PUBKEY_MISMATCH`
5. SA 鍵で RS256 の Custom Token（`uid = deviceId`、1h）を手書きで組み立てて返す。`firebase-admin` は Workers で動かないので使わない

## `/pair/token`（Bridge 用）

`{ sessionId, pairingNonce }` を受け取り、`sessions/{sid}/PairingNonce` と一致し、session が 1h 以内なら `uid = sessionId`・5 分期限のトークンを返す。PairingNonce は PC が session 登録時に生成し、QR に `sid` / `nonce` / `pk` / `name` を載せる。

レート制限: `/auth/token` は IP あたり 60 回/分・device あたり 30 回/分、`/pair/token` は session あたり 5 回/分。SA 鍵は Worker secret に `FIREBASE_PRIVATE_KEY` と `FIREBASE_CLIENT_EMAIL` へ分けて入れた。

## クライアント

- 起動時に `FirebaseAuthClient.SignInAsync()` が `/auth/token` を叩き、`signInWithCustomToken` で idToken を得てメモリに保持する（refreshToken は永続化しない）。
- 全リクエストに `?auth=<idToken>` を付ける。独自の HttpClient 経路（`GetPresenceLastSeenAsync`）にも個別に付ける。
- 50 分ごとに再サインインし、`IdTokenRefreshed` で SSE 購読を張り直す（1h で失効するため）。
- 429 / 5xx / 接続失敗は指数バックオフ + jitter（上限 300s）。`CLOCK_SKEW` は時計同期を促すモーダルを出す。
- AOT のため JWT ライブラリは追加しない。JWT は decode しない。

## identity.key 紛失リカバリー

`401 DEVICE_PUBKEY_MISMATCH` を受けたら「端末識別の鍵が壊れています」モーダルを出す。

- **やり直す**: 鍵と DeviceId を作り直し、`peers.json` を空にして再サインインする
- **後で**: オフラインで起動する

README に「`identity.key` を削除しない」旨の警告を載せる。
