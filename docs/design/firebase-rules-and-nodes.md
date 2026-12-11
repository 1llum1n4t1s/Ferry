# Firebase ノード構造・rules・脅威モデル（履歴）

> [firebase-auth-pair-ssot.md](firebase-auth-pair-ssot.md) の詳細。Firebase は撤去済み。

## ノードと rules の要点

| ノード | 内容 | 読み書き条件 |
|---|---|---|
| `sessions/{sid}` | DisplayName, CreatedAt, PublicKey, PairingNonce | 書込は `auth.uid == $sid` かつ CreatedAt が server 時刻 ±60s |
| `pairings/{deviceId}/{pid}` | SidA/B, NameA/B, PkA/B, CreatedAt | `auth.uid == $deviceId`。PC と Bridge が両端末分を atomic に書く |
| `pairs/{pairId}` | PairId, NameA/B, CreatedAt | uid が 32 文字、pairId が `^[a-f0-9]{32}_[a-f0-9]{32}$`、uid で始まるか終わる |
| `signaling/{pairId}` | offers / answers / endpoints | pairs と同じ条件に加え、各 sender 子ノードは `auth.uid == $sender` |
| `presence/{deviceId}` | LastSeen（±60s）, DisplayName, Version | 読みは `auth != null`、書きは本人だけ |

ルートは `.read` / `.write` とも false。各フィールドは型と長さを validate し、`$other` は拒否する。

## 信頼境界

- PC: `identity.key` の ECDSA 署名で deviceId の所有を証明する。
- Bridge: QR スキャンという物理操作と PairingNonce を根拠に、5 分だけ有効なトークンを使う。
- Worker + KV: SA 鍵を保持し、公開鍵の binding を管理する。

## 塞いだ脅威

- Ghost peer の注入（匿名 Bridge を廃止し、`auth.uid == $deviceId` を強制）
- deviceId のなりすまし（署名チャレンジ + first-write-wins）
- 他人の pairs / signaling への書込、signaling の sender なりすまし

## 受け入れた残留リスク

- presence はトークンを持つ誰でも読める（ペア相手の online 検知と区別できない）
- probe の nonce ノードでは From を rules で検証できない（暗号配線で補う）
- 同じ P-256 鍵を ECDH と ECDSA で兼用している（NIST の推奨外）
