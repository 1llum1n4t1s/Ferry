# Firebase Auth 導入の移行順序・検証・ロールバック（履歴）

> [firebase-auth-pair-ssot.md](firebase-auth-pair-ssot.md) の詳細。Firebase は撤去済み。

## 移行順序

1. SA 鍵を発行し、Anonymous Auth を有効化する（Console）
2. Worker に `/auth/token` / `/pair/token` を実装し、KV と secret を用意する
3. クライアントを実装する（署名、AuthClient、auth 注入、PairSync、削除キュー、紛失 UI）
4. Bridge を Custom Token 化する（`firebase-auth-compat.js` を SRI 付きで読み込み、`signInWithCustomToken`、multi-path update、コード貼付経路も同じ helper を使う、購読 path を `pairings/{sid}` に変更）
5. テストをすべて通す（AuthClient / PairSync の xUnit、Worker の vitest、RTDB emulator での rules 検証）
6. v1.0.62 を配布し、2 台で更新・ペア作成・削除を確認する
7. `firebase-cleanup.yml` を SA 認証化する（`--fail-with-body`、端末別構造に合わせた 2 段ループ、dry-run）
8. presence の `Version` が両 PC とも 1.0.62 であることを確認する
9. **`firebase deploy --only database`（不可逆）**

順序を守らないと、cleanup が無音で止まるか、Bridge かクライアントが全停止する。

## 実機チェック（別 NAT・2 台）

- 認証: 両 PC と Bridge がトークンを取得でき、全操作が `?auth=` 付きで通る。不正な署名・ts・公開鍵不一致で 400 / 401 になる
- ペアリング: 両端末の `pairings` path に書かれ、`pairs` が作られる（責任者または fallback）
- 削除: 相手のリストから消える。相手がオフラインでも、起動後に連続 404 で消える。サーバー側も削除されている
- 長時間: 1h を超えても watch と signaling が続く（refresh と再購読）
- 互換: UDP 転送、暗号トグルの ON / OFF、PairSecret の保持
- 攻撃: 他人の pairings / pairs / sender キーへの書込が PERMISSION_DENIED になる
- 紛失: `identity.key` をリネームするとモーダルが出て、やり直す / 後で の両方が動く

## ロールバック

- rules deploy の後: git で旧 `database.rules.json` を戻して再 deploy する（Console での編集はファイルに残らないので使わない）
- Worker の障害: `wrangler rollback`。5xx のときだけ、キャッシュした idToken を使い続ける
- Anonymous Auth の設定: Console で手動で戻す
