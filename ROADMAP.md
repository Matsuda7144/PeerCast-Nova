# Roadmap

## 現在のバージョン（v0.8.2）

現在の開発・配布バージョンは `v0.8.2`（正本: `Directory.Build.props`、機能概要: [README.md](README.md)）です。`v0.1.0` の MVP 完了後に統合された主な機能・改善は次のとおりです。

- Modern UI（ライト／ダーク／システム設定追従テーマ即時切替、テーマ対応タイトルバー／スクロールバー、サブウィンドウ・モーダルダイアログ・リレーツリー詳細カードのテーマ統一、チャンネル名／詳細省略時のホバーツールチップ、高 DPI・スプリッター復元・詳細カード・お気に入りグループ化＆チャンネル別通知音・視聴履歴・NG フィルタ・左ペイン「NG」「フィルタ」タブ・日本語統合設定画面・アプリ内ワンクリック自動更新）とテーマ／レイアウト改善
- 内蔵 `libmpv` プレイヤー（自動セットアップ・PCRPlayer 風下部ステータスバー詳細表示・詳細ツールチップ・配信経過時間／現在時刻切替・枠なし／ミニプレイヤー時の右上ホバーボタン・音声出力デバイス切替・チャンネル別音量記憶・リアルタイム音量自動調整・複数窓の排他音声フォーカス・A/V 音ズレ補正・アスペクト比／黒帯クロップ／ズーム・ハードウェアデコード切替・スナップショットのクリップボードコピー／保存先変更・低遅延再生・マウスジェスチャー・ミニプレイヤー（PiP 風小窓）モード・BBS 機能強化（引用・アンカー参照・URL 起動・次スレ検出・簡易 NG・選択テーマ追従・コメント OSD 切替／横常時表示サイドパネル）・録画中チャンネルの追っかけ再生・録画／追っかけ再生からの無劣化 MP4 クリップ切り出し・録画済み `.flv` / `.mp4` 再生）および外部プレイヤー連携
- 手動／ルールベース自動録画・タイムシフト保管（保持期限・最大容量による自動削除／永久保存への昇格）・純 C# 無劣化 MP4 変換（Classic / Enhanced FLV リマックス）・録画完了後の自動 MP4 変換・録画ライブラリ／履歴 UI（ライブラリ除外整理）・保存先設定
- 設定・YP・お気に入り・NG・フィルタ・録画ルール・配信プリセット・チャンネル別音量記憶の一括 ZIP バックアップ／復元、および PeCaRecorder（`PeCaRecorder.ini` / `Filter.ini`）からの設定インポーター
- OBS RTMP / Enhanced RTMP v2（AV1・HEVC・VP9・Opus 等）取り込みとローカル配信ホスト・自局配信のローカル直接再生／録画・配信中メタデータ即時反映（YP・下流ピア）・OBS ブラウザソース向けオーバーレイ出力（HTTP / SSE）・配信プリセット管理・YP アナウンス・UPnP IGD / NAT-PMP ポート自動開放・ポート開放確認
- スマートリレー復旧・リレーツリー表示・チャンネル通知音カスタマイズ（グローバル／チャンネル別任意音声ファイル対応）
- セキュリティ強化（ローカル HTTP サーバーの `Host` / `Origin` / `Sec-Fetch-Site` 検証・タイムアウト、YP 初回 DNS 解決先 IP 検証による SSRF 対策、UNC／デバイスパス／ADS 拒否＆バックアップ復元時警告、暗号論的ランダム OBS RTMP ストリームキー生成）

## 今後の方向性・保留事項（Post-v0.8.2）

- **ネットワーク／リレーの実機検証・拡張**: Smart Relay Phase W（基本 WAN 実機受入は `v0.8.2` で確認済み。満員時 `503`/`HOST` 紹介実機・下流 PeerCastStation 相互接続・終了時 Unmap は継続確認）、IPv6 WAN リレー対応、UPnP IGD / NAT-PMP の実機ルーター互換性継続改善
- **大規模機能（現在保留中）**:
  - マルチトラック／マルチビットレート配信
  - Web UI ダッシュボード

## Smart Relay Phase W

[ADR-0495](docs/adr/ADR-0495-shared-public-smart-relay-owner-and-nat-integration.md)
and [PCN-0505](docs/reviews/PCN-0505-SHARED-PUBLIC-SMART-RELAY-OWNER-AND-NAT-INTEGRATION.md)
integrate the existing shared public listener, current Owner/Admission, channel
directory and central NAT manager with opt-in fixed-port GUI Relay. Recovery
keeps the public listener but ends old media children before a fresh HEAD.
Default OFF and next-start connection settings remain explicit. Managed TCP
coverage is separate from Internet/router/Station/native acceptance.
**2026-12-29（`v0.8.2`）に WAN 実機の基本受入を確認済み**: 自動ポート開放（`Port ● 開放`）および共有公開ポート `7144` 経由で、実上流（`VP 27`・`FLV / 1000 kbps`）から受信したチャンネルの別 PC 実再生、リレーツリー表示および RT-4 個別下流切断（メイン PC 視聴・上流維持）、別 PC 側の Phase C 自動再接続、停止時のソケット／リレー枠クリーンアップを確認しました（詳細は [PCN-0505](docs/reviews/PCN-0505-SHARED-PUBLIC-SMART-RELAY-OWNER-AND-NAT-INTEGRATION.md)）。
満員時 `503`＋`HOST` 紹介実機、下流実 PeerCastStation 相互接続、アプリ終了時 Unmap、IPv6 WAN、node SID migration、advanced relay GUI は引き続き今後の検証／拡張項目です。

## Smart Relay Phase C

[ADR-0494](docs/adr/ADR-0494-opt-in-smart-relay-recovery.md) and
[PCN-0504](docs/reviews/PCN-0504-OPT-IN-SMART-RELAY-RECOVERY.md) record opt-in
upstream recovery, bounded discovery, persistent low-frequency retry and safe
media-generation boundaries in the existing Coordinator/GUI Relay. Default
behavior stays unchanged; actual Station/physical acceptance and mandatory
Phase W public-listener/WAN integration are recorded separately above.

## Smart Relay Phase B

[ADR-0493](docs/adr/ADR-0493-owner-scoped-pcp-host-directory-and-referrals.md)
and [PCN-0503](docs/reviews/PCN-0503-OWNER-SCOPED-PCP-HOST-DIRECTORY-AND-REFERRALS.md)
record owner-scoped PeerDirectory, bounded HOST intake and standard capacity
referrals through the existing Coordinator/server. Recovery, node SID migration,
BCST routing and mandatory WAN integration/physical acceptance remain later work.

## Smart Relay Phase 0 / A-1

[ADR-0492](docs/adr/ADR-0492-typed-pcp-quit-compatibility-without-identity-migration.md)
and [PCN-0502](docs/reviews/PCN-0502-TYPED-PCP-QUIT-COMPATIBILITY-WITHOUT-IDENTITY-MIGRATION.md)
record current ID/Owner contracts and the minimal standard PCP QUIT compatibility
implementation. Phase B referral generation, automatic recovery and mandatory
WAN integration/physical acceptance remain separate completion gates.

## Product MVP and current status — Complete

The Version 0.1.0 product MVP is complete and integrated into main. Its accepted scope is playback and relay on the existing PeerCast／PeerCastStation network, with straightforward channel selection, start/stop, connection status, and recoverable errors. A recorder, advanced UI, and a Nova-only mandatory protocol are outside the MVP.

main `8caf7069c54c879fd1a7eb2683ab214a337aa883` includes landed PR #245/#246. Resulting-main CI run `36020495159` / job `107703845407` reports Restore, Build, Test, and Format all SUCCESS; physical acceptance is also complete as separate evidence.

- MVP PLAYBACK: ESTABLISHED / INTEGRATED INTO MAIN
- MVP RELAY: ESTABLISHED / INTEGRATED INTO MAIN
- MVP OVERALL: ESTABLISHED / INTEGRATED INTO MAIN
PEERCAST NOVA MVP IMPLEMENTATION: COMPLETE

The accepted playback path hands PCP input through a loopback-only HTTP-FLV endpoint to a compatible external player, including PCRPlayer and DSPlayer. This path meets the MVP playback requirement. The bounded PCP Relay flow meets the relay requirement. Nova-managed playback, regular MP4 production playback through that additional route, Windows output expansion, productization, and post-MVP hardening are later work, not MVP blockers.

The engineering milestones below record bounded implementation and validation slices, including additional post-MVP managed-playback work. A completed parser, decoder boundary, CI run, or controlled physical observation applies only to its stated scope. Read [PROJECT_CHARTER.md](docs/PROJECT_CHARTER.md) for product principles and [README.md](README.md) for the current user-facing route.

## OBS broadcasting foundation — Managed library implementation（初期基盤フェーズの記録）

OBS配信基盤の初期導入レーンは [ADR-0491](docs/adr/ADR-0491-loopback-OBS-RTMP-FLV-ingest-foundation.md) / [PCN-0501](docs/reviews/PCN-0501-LOOPBACK-OBS-RTMP-FLV-INGEST-FOUNDATION.md) に記録しています。[headless publish channel foundation](docs/headless-obs-publish-channel.md) はloopback RTMPから既存relay/HTTP-FLVとmanaged parserまでを接続します（GUI 統合・Enhanced RTMP v2・オーバーレイ等の現行実装は上記の `v0.8.2` セクションを参照してください）。

## 0.0.1-0.0.4 Network Foundation — Verified

- Foundation／Core lifecycle
- bounded TCP／PCP／Channel
- official PeerCastStation compatibility
- Relay fan-out and controlled real-media relay verification

## 0.0.5 Playback Foundation — Verified

- separate `Nova.Playback` project（現行ソリューションでは `Nova.Playback.Contracts` へ整理済み）
- bounded encoded input
- replaceable decoder lifecycle
- canonical decoded output contract
- backend provenance and audit boundaries

## 0.0.6 Decoder and Output Boundaries — Implemented; managed-path app composition pending (Post-MVP)

- verified FFmpeg runtime lease and ABI gate
- native context through packet／frame processing
- managed copy、conversion、awaited delivery
- bounded scheduler and Windows output probe／activation／binding／stream／buffer boundaries

## 0.0.7 Timing and Late-aware Dispatch — Implemented

- monotonic timing
- late-item policy
- reservation handling
- finite pumping

## 0.0.8 Recovery, Demux, and Parameter Binding — Verified

- recovery and finite run budgeting
- diagnostic native packet／frame path
- managed frame copy, conversion, scheduler ingress, and late-aware dispatch
- bounded demux output contract
- pure managed bounded FLV v1 parser
- parser-to-decoder composition review
- exact FLV session decoder-parameter binding

## 0.0.9–0.0.10 Managed Playback & Recording History

- `0.0.9`（Source-bound Native Decoder and Packet Ownership）および `0.0.10`（Controlled Native Activation, Bounded ISO BMFF/MP4 Foundation, and Recording Core Closeout）の詳細履歴は [docs/history/ROADMAP-HISTORY.md](docs/history/ROADMAP-HISTORY.md) へ分離しました。

## CI policy

GitHub Actions is the normal automatic CI for pushes to main and Pull Requests. It runs restore, Release build, the full solution test suite, and format verification on Linux (`ubuntu-latest`) and Windows (`windows-latest`). CircleCI is retained as a manual fallback for a GitHub Actions run that cannot start, such as a provider outage or usage-limit condition; it is not a routine parallel gate. Verify results against the exact source SHA.

Routine CI does not perform physical Windows audio/video acceptance. Managed results, controlled native runs, operator-observed output, and release acceptance remain separate evidence.

## Platform and dependency policy

- retain `net10.0`
- avoid speculative production dependencies
- keep FFmpeg host-installed and dynamically loaded
- do not bundle, mirror, rehost, download, or install FFmpeg in the default distribution
- preserve explicit-directory and checksum／ABI verification for user replacements
- do not convert host attestation into Nova review approval
- Nova.Windows owns the application window and dispatcher implementation; Playback borrows only the required contract and window token
- keep Windows native output resources under one owner thread
- keep output generation equal to the active decoder generation
- make device loss terminal unless a later ADR defines a new complete lifecycle
- distinguish controlled managed integration from physical native activation evidence
- distinguish readiness evidence from physical authorization
- never reuse a consumed one-run authorization
- record provenance and redistribution permission for third-party assets

## Historical 0.1.0 Genesis acceptance plan — Superseded

The checklist below preserves the earlier 0.1.0 planning gate for history. It
was superseded by the completed and integrated MVP status above; none of these
items is a current MVP blocker. Work that remains desirable for the additional
managed playback route or productization belongs to the post-MVP roadmap.

- existing PeerCast／PCP／FLV production playback
- regular non-fragmented MP4 production playback for selected H.264／AVC and AAC
- bounded regular MP4 demux ownership and production composition
- reuse of the existing FFmpeg decoder infrastructure and verified runtime boundary
- reuse of the existing scheduler and D3D11／WASAPI output lifecycle
- exact built-in approval and explicit host-attested replacement boundary
- finite application-owned Windows lifecycle composition
- finite decoded buffering and output lifecycle
- controlled real native decode evidence
- controlled accepted visible video evidence
- controlled accepted and recognizable audio evidence
- paired video／audio admission
- minimal user-facing `Nova.App` composition and portable distribution

The earlier plan excluded fragmented MP4 production playback, MP4 streaming,
recorder, installer, signing, updater, automatic device-loss recovery, complete
A/V resampling and drift correction, advanced GUI, and broad codec support beyond
the selected H.264／AAC scope. These exclusions are retained as historical MVP
scope; future additions remain post-MVP work.
