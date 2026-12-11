# 主要データフロー

[DESIGN.md](../../DESIGN.md) の補足。ペアリング、接続確立、ファイル転送、プレゼンスの流れと制約をまとめる。

## ペアリング

1. 各 PC が長期 ECDH 公開鍵を含む一時セッションを D1 へ登録し、QR コードを表示する。
2. スマートフォンの Bridge ページが 2 台分の nonce を Worker へ送る。
3. Worker が nonce を不可分に claim し、D1 `pairs` と両 device 宛ての通知 outbox を同じトランザクションで作る。DeviceDO が通知を永続受理した宛先だけ配送済みにする。
4. 各 PC は公開鍵から PairSecret を導出し、ペア情報を `peers.json` へアトミックに保存する。

PC 間のコード貼付経路は、永続 deviceId と短命 nonce を組み合わせたワンタイムコードを使う。呼び出し元の cfToken と相手 nonce の所有を検証し、成立時に nonce を単回消費する。

通知の一時障害は毎分の有界な outbox 再送と、本人の inbox 接続時の再送で復旧する。再送で作成時刻や 1 時間の期限を延長しない。解除・再ペアには新しい世代を割り当て、古い成立通知や解除通知が新しい状態を上書きしないよう DeviceDO の保存・再生でも照合する。重複配送を許す再送方式とし、無期限配送やクライアント再起動後の古い通知受理は保証しない。

## 着信検知と接続確立

1. 各アプリは共有の inbox WebSocket を 1 本保持し、offer 書き込み時の接続ノックで該当 listener を起こす。低頻度 HTTP poll は WebSocket 障害時の安全網である。
2. offer 側は IPv6 dual-stack TCP listener を先に開き、STUN 情報のない offer-v1 を送る。answer 側は広告された IPv4 / IPv6 を順番に試す。
3. TCP 失敗後だけ両側が STUN を実行し、offer-v2 と answer 側 endpoint を交換して UDP ホールパンチを行う。
4. UDP も失敗した場合だけ、両 peer が同じ RelayDO room へ入室する。現行クライアントは fresh な cfToken が無ければ relay に接続しない。

STUN は Cloudflare (`stun.cloudflare.com:3478`) を主、Google (`stun.l.google.com:19302`) を従とし、自前の STUN / TURN は運用しない。

同時接続では deviceId の辞書順で大きい側が相手の新しい offer を確認できた場合、answerer の listener に委譲する。委譲先の接続完了を待ち、未成立なら listener の停止完了と最終状態を確認してから offerer として再試行する。sender ごとの key は offer の相互上書きを防ぐが、確認時点で相手の offer がまだ無い同時ウィンドウまでは解消しない。

## ファイル転送

1. 送信側が `FileMeta` を送り、受信側の `FileApprove` を待つ。未承認の状態では保存先のフォルダもファイルも作らない。
2. 承認後に保存先を安全に確定し、`CreateNew` で既存ファイルの上書きを防ぐ。承認待ちは peer ごと 32 件、全体 128 件に制限する。
3. 送信側が TransferId 付き 64 KiB チャンクを送り、受信側は chunk index のオフセットへ書く。relay 経路では累積 FlowAck で送信先行量を制限する。
4. 受信完了時に SHA-256 を照合する。対応相手との送信は peer・TransferId・試行 token が一致する検証結果 ACK を待ち、成功時だけ完了にする。結果不明のタイムアウトは失敗表示にし、自動再送で保存済みファイルを重複作成しない。不一致、拒否、キャンセルは相手側へも伝える。接続断後のレジュームは先頭から再送する。

受信承認は承認待ちの `ReceiveState` を維持したまま進め、旧形式チャンクのバッファも引き継ぐ。ファイル作成と中断処理の競合では状態の所有権を確認し、中断済みの転送を再登録せず、作成済みの部分ファイルを回収する。Reject と遅延 FlowAck の返送先は受信状態の peer を使い、状態索引の削除後も別の接続へ流さない。

フォルダ保存先は peer・送信操作の BatchId・ルートフォルダで分離する。同じバッチの後続メタデータが未着でも終了通知まで予約し、終了通知後も承認待ち・受信中があれば最後の終端まで保持する。終了済み識別子や活動のない孤立バッチは 30 分で回収し、peer ごと 128、全体 512 の上限では既存転送を追い出さず新規バッチを拒否する。旧版の BatchId がない転送は従来の peer・ルート単位の寿命を使う。結果 ACK も承認応答で試行 token を echo した相手とだけ交渉し、旧版のワイヤ形式を維持する。

## プレゼンスとペア同期

クライアントは自分の presence を定期更新し、前面表示中だけ peer の `lastSeen` を ETag 付きで取得する。シグナリングと peer presence の参照は `PAIR_LEDGER_MODE` に従う。`required` は D1 の正式ペアだけを許可し、台帳未登録の要求を DO 起動前に拒否する。現行の `transition` は旧ペアとの互換性のため台帳未登録と D1 binding 未設定を許可するが、D1 の照会エラーや不正なモード値は両モードとも拒否する。remote unpair は inbox push を受けて D1 の不在を再確認後に即時反映し、`PairSyncService` の定期照合と前面復帰時の即時照合を安全網にする。
