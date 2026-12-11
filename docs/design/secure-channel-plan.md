# P0-SEC: E2E 暗号配線の計画（履歴）

> [rere-deferred-implementation-plan.md](rere-deferred-implementation-plan.md) から分離。現行の暗号仕様は [DESIGN.md](../../DESIGN.md) を参照。

## 背景

暗号コア（`PairCrypto` の ECDH P-256 + HKDF、`SecureSession` の AES-GCM + HMAC + anti-replay、`PairingHandshake`）は実装済みだったが、どこからも呼ばれておらず、転送は平文だった。リレーは `live.length >= 2` だけで入室を判定していたため、pairId を知る第三者が席を奪えた（A1-002）。受信側は transport の接続だけを信頼していた（A1-003）。

## Phase

1. **ペアシークレットの確立**: `DeviceIdentity` が長期 ECDH 鍵を `%APPDATA%\Ferry\identity.key` に永続化する。QR に `&pk=` を付け、session / pairing / Bridge で公開鍵を運ぶ。ペア成立時に ECDH で `PairSecret` を導出し、`PairedPeer` に保存する。
2. **HMAC ゲート**: 接続が成立した直後に `SecureHello(0x30)` / `SecureConfirm(0x31)` で相互認証する。認証が済むまで受信データを通さず、不一致なら切断する。
3. **AES-GCM 封筒**: `EnableSecureChannel`（当時の既定は OFF）が ON で、両端が `PairSecret` を持つときだけ封筒化する。片側が非対応なら平文にフォールバックする。状態機械は自己ネゴシエーションで、attach の race に備えて Init をバッファし、順不同のメッセージも救済する。
4. **Firebase rules + Auth**: 防御の多層化であり、機密性の必須要件ではない。`auth.uid` を deviceId に一致させるには Custom Token が必要で、rules の deploy は不可逆なので別計画にした（[firebase-auth-pair-ssot.md](firebase-auth-pair-ssot.md)）。

2026-06-18 の時点で Phase 1〜3 のクライアントコードと単体テスト、設定 UI のトグルまで実装済み。フラグが OFF なら送受信はバイト単位で従来と同じだった。

## リスク

- ゲートが正規のピアを誤って弾くと全接続が壊れる。そのため既定 OFF と平文フォールバックで段階的に導入する。
- Bridge の配布がずれて pk が届かないと、暗号が無効になり平文に落ちる（致命的ではない）。

## 実機検証

別回線の 2 台で確認する。

1. 両端の `peers.json` に `PairSecret` が保存される
2. ON にして接続すると「暗号セッション確立」のログが出て、転送が成功する
3. 攻撃者役がリレーの席を奪うと、HMAC 不一致で弾かれる
4. pk を持たない旧ペアでも平文で接続できる

完了するまで、既知の制限の「平文」の記述は消さない。
