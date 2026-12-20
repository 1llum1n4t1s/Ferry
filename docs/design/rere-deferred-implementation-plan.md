# rere レビュー deferred 項目 実装計画

> 履歴資料（`/rere`、2026-06-18）。現行の設計は [DESIGN.md](../../DESIGN.md) を参照。

仕様変更・設計判断・2 台実機での検証が要るため、即時の実装を見送った指摘の計画。接続の race・NAT 越え・暗号ハンドシェイクはユニットテストでは保証できないので、どの項目も別回線の 2 台実機で確認するまで完了としない。

## 項目

- **P0-SEC E2E 暗号配線**（#D-001b / A1-001〜004 / A2-002）: ペアシークレット、HMAC 相互認証ゲート、AES-GCM 封筒。最優先。→ [secure-channel-plan.md](secure-channel-plan.md)
- **D-006 差分レジューム**: 切断時の部分ファイル削除と衝突するため、部分ファイルの寿命から設計し直す。→ [differential-resume-plan.md](differential-resume-plan.md)
- **D-005 role の決定論化**: deferral の TOCTOU で両者が offerer になり、15〜30s 遅れる問題の根治。→ [deterministic-role-plan.md](deterministic-role-plan.md)
- **D-004 UDP 信頼性 → QUIC**（D-003 リレー backpressure はリレー転送の撤去により対象外）: → [udp-reliability-plan.md](udp-reliability-plan.md)
- **D-001 複数ペア同時接続**: スタック全体が「同時に 1 ペア」を前提にしている。対応するかは製品方針で決める（1:1 ツールのままなら現状が正しい）。採用する場合は `peerId → ConnectionSession` に集約し、受信の振り分けを transport 直結にする。暫定の止血は、転送中のピアから接続を切り替えるときに VM 層で警告するゲート。
- **D-002 シグナリング基盤**: RTDB を 400ms で poll していた問題。その後 Cloudflare DO へ移行して解消した（[cf-only-migration.md](cf-only-migration.md)）。
- **F-003 Firebase Spark 枠の監視**: GCP Cloud Monitoring のアラートで egress を監視する案だった。Firebase の撤去で不要になった。
- **A1-004 probe offer の SSRF**: `From` は自己申告なので、pairId を知る第三者がプローブを踏み台にできる（実害は接続試行まで）。根治は P0-SEC の HMAC ゲートに統合する。宛先を private レンジに制限すると正規の cross-NAT probe が壊れるため採らない。

## 推奨順序

1. P0-SEC（Phase ごとに実機確認）
2. D-006（SHA-256 検証が安全網になるため中リスク）
3. D-005（接続の中核なので高リスク。同時接続の実機検証を十分に確保してから）
4. D-004 の暫定改善（RTT 推定）
5. D-001（製品方針の判断が先）
