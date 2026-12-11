# D-006: 差分レジュームの計画

> [rere-deferred-implementation-plan.md](rere-deferred-implementation-plan.md) から分離。

## 現状（2026-06）

`ResumeTransferAsync` は `startChunk=0` から全部を送り直す。受信側は承認時にファイルを作り直し、`ResumeResponse` は常に false を返す。受信側は順不同の Seek 書込と `ReceivedChunkSet` ビットマップを持っているが、使っていない。

## 設計上の障害

切断時には部分ファイルを削除している（`TransferService.OnConnectionLost`、rere #D-005 / #F-014）。差分レジュームは「部分ファイルとビットマップが切断後も残る」ことが前提なので、この削除とぶつかる。プロトコルの変更だけでは済まず、部分ファイルの寿命から設計し直す必要がある。

## 手順

1. `ReceivedChunkSet` を `.ferrypart` メタとしてディスクに保存する。少なくとも、同じプロセス内の一時的な切断では `_receiveStates` を捨てない。
2. 切断時の削除を「レジュームできるなら残し、TTL 超過か明示キャンセルで削除」に変える。
3. `ResumeRequest(0x20)` に対し、`ResumeResponse(0x21)` で未受信 chunk のビットマップを返す（`ParseResumeResponseV2` の足場を使う）。
4. 送信側は欠けた chunk だけを送る（既存の skip ロジックを流用）。
5. 受信側は既存の部分ファイルに書き足す。最後の SHA-256 検証は今までどおり行う。

影響範囲は `TransferService`、`FileChunker`、`TransferProtocol`。

## リスク（中）

最後の SHA-256 検証が安全網になる。不一致なら転送失敗として全量の再送に落ちるだけで、壊れたファイルが黙って残ることはない。プロセスの再起動をまたぐにはビットマップの永続化が必要で、なければ従来どおり全量を再送する。

## 検証

数 GB の転送を 50% / 99% で切断して再接続し、次を確かめる。

- 欠けた分だけが再送される（ログの chunk 数）
- SHA-256 検証が通る
