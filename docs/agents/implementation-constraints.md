# 実装・検証上の制約

[AGENTS.md](../../AGENTS.md) の補足。領域別の不変条件と、変更時に確認する内容をまとめる。

- 接続確立中の送信は既存接続に相乗りし、中断後も Connecting を抜けるまで待つ。InFlightConnectJoinMs（30 秒）と ConnectSettleWaitMs（3 秒）の経路を変更する場合は、ConnectionServiceInFlightJoinTests と実際の接続・送信経路を確認する。役割調停と同時接続の制限は [DESIGN 詳細](../design/data-flows.md#着信検知と接続確立) を参照する。
- 接続状態の遷移・transport の差し替え・切断通知を変更する場合は、複数 peer の同時利用で別 peer の Session を書き換えないことを ConnectionServiceMultiPeerSessionTests で確認する。transport の据え付けは InstallSessionTransport に集約し、旧 transport はイベントを外してから破棄する（逆順だと旧接続の切断通知が新しい接続を切断扱いにするため）。
- 接続先の IP をログや例外文に含める場合は Util.Logger.MaskIp を通す。Release でも Info 以上がログファイルに残り、例外文も呼び出し側でそのまま記録されるため。
- Native AOT 向けに、JSON モデル追加時は対応する JsonSerializerContext も更新する。Debug の開発ツールのアタッチは Program.cs の WithDeveloperTools() に集約し、画面側で二重にアタッチしない。起動に関わる変更はビルドだけで終えず、[ローカル起動](build-and-test.md)で確認する。
- 暗号ハンドシェイクを変更する場合は、PairSecret を持つペアと旧ペアの互換経路を区別して確認する。認証と転送の不変条件は [DESIGN 詳細](../design/invariants.md) を参照する。
- settings.json / peers.json の保存は一時ファイルからのリネームと破損 JSON の .corrupt-* 退避を維持する。DeviceId の再生成はペア関係に影響するため、保存・読み込みの変更時は既存 ID の保持を確認する。
- 受信承認・中断を変更する場合は、ファイル作成待ち中の切断/拒否/取消で状態が復活せず部分ファイルが削除されること、複数 peer 接続で Reject が元の送信 peer に届くこと、同名フォルダの保存先が peer と転送終了をまたいで混在しないことを確認する。
- 受信結果 ACK・フォルダ送信バッチを変更する場合は、誤 peer / TransferId / 試行 token の ACK で完了しないこと、結果不明時に自動再送しないこと、終了通知より前のメタデータ間隔で保存先を解放しないこと、旧版との互換経路を回帰検証する。寿命・上限と交渉条件は [DESIGN 詳細](../design/data-flows.md#ファイル転送) を参照する。
- relay の実装・デプロイ手順は [infra/cloudflare/relay/README.md](../../infra/cloudflare/relay/README.md)、障害切り分けは [docs/operations/runbook.md](../../docs/operations/runbook.md) を参照する。使用量の確認は Cloudflare GraphQL Analytics の workersInvocationsAdaptive / httpRequestsAdaptiveGroups を使う。
- relay の D1 schema は Worker 配信と別に適用する。認証鍵移行では [relay README の移行手順](../../infra/cloudflare/relay/README.md#論理フェンスでの切替) に従い、承認済み snapshot・フェンス証跡・全件照合を確認してから ready にする。D1 正本への切替後は旧 KV writer / 旧 HMAC 版へロールバックしない。
- Firebase と旧 VPS の ferry-relay / coturn を実行・配信経路に戻さない。現在のバックエンド構成は [DESIGN 詳細](../design/components.md)、移行理由は [docs/design/cf-only-migration.md](../../docs/design/cf-only-migration.md) を参照する。
- 配布処理を変更する場合は、`build/scripts/verify-release.py` と `scripts/release-local.ps1` の成果物検証も照合する。CI の package / feed 検証、公開前の証拠集約と R2 同版照合を省略せず、対象 OS で生成した実物を検証する。検証対象と公開対象の一致、および同じ version の配布物を異なる内容で上書きしない境界は [DESIGN 詳細](../design/release-boundary.md) を参照する。
