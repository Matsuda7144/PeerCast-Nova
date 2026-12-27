# Changelog

## [Unreleased]

## [0.8.2] - 2026-12-28

- **多層防御のセキュリティ強化（HTTP / リダイレクト / 自動更新 / `mpv.conf` / RTMP / BBS / 録画ファイル操作）**:
  - ループバック HTTP-FLV 再生エンドポイント（`PcpHttpFlvPlaybackHost`）に `Sec-Fetch-Site` 検証を追加し、`same-origin` / `none` 以外のクロスサイト系リクエストを拒否するようにしました。
  - 更新確認（`NovaReleaseUpdateChecker`）および公式 `libmpv` 自動導入（`LibMpvRuntimeProvisioner`）の自動リダイレクトを無効化し、承認済み GitHub / CDN HTTPS ホスト（ポート 443・認証情報なし・最大 5 回）のみ手動追従するように統一しました。`libmpv` 初期ダウンロード URL も認証情報なし HTTPS を必須化しました。
  - 自動更新（`NovaReleaseUpdater.TryLaunchVerifiedUpdate`）で起動直前に `ExpectedSha256` と対象ファイルを再照合する TOCTOU 対策を追加し、ポータブル ZIP 時の `explorer.exe` 起動にも `"` 含有時のフォールバックを追加しました。
  - `mpv.conf` 予約オプション保護（`LibMpvPlaybackClient`）に IPC・任意ファイル書き込み・外部実行系オプション（`input-ipc-server` / `log-file` / `stream-record` / `ytdl-path` 等。画質プリセット用 `profile` は維持）と、リスト修飾サフィックス（`-append` / `-add` / `-pre` / `-set` / `-clr` / `-remove` / `-toggle` / `-del`）を除去した正規化照合を追加しました。
  - OBS RTMP ストリームキー照合（`ObsRtmpProtocolSession.RequireStreamName`）を UTF-8 の SHA-256 ダイジェストに対する定数時間比較（`CryptographicOperations.FixedTimeEquals`）に変更し、非文字列を明示的に拒否するようにしました。
  - BBS 解析の正規表現（`BbsNextThreadDetector` / `BbsUrlParser`）にも `matchTimeoutMilliseconds: 1000` と `RegexMatchTimeoutException` 捕捉を統一適用しました。
  - 録画ファイル操作（`GenesisRecordingFileContextActions`）で UNC／デバイスパス／混在スラッシュ／代替データストリーム（ADS）／制御文字／相対パス拒否の検証を `RevealInExplorer`・`DeleteFile`（および `SystemGenesisRecordingFileContextEffects`）へも共通化しました。

- **内蔵プレイヤー（`libmpv`）BBS コメントポップアップのホバー対象をスレッドタイトル文字列上に限定（意図的仕様）**:
  - スレッドバー行全体ではなく、中央に描画されたスレッドタイトル文字列上へマウスホバーしたときのみコメントポップアップを表示・維持するように修正しました（左右余白でのホバー／ホイールによる誤表示を防ぐため。タイトルから余白へ外れた場合も即座に閉じます）。
  - 行の左右余白で反応しない挙動はバグではなく意図的な仕様であることを、コードコメント・単体テスト・本履歴へ明記しました。
- **上部ステータスバー下端枠線の途切れを修正**:
  - ステータス表示（`Relay ... Port`）および検索アイコン（虫眼鏡）の配置高さを他コントロールと同じ `y = 2`・高さ `24`（`GenesisGuiNextTopBarLayout.ControlTop` / `Height`）に統一し、トップバー下端の 1px 枠線が途切れずに全幅で描画されるようにしました。
  - ステータスセル間の縦区切り線インセットを調整し、トップバー基準での表示位置を維持しました。

## [0.8.1] - 2026-12-21

- **内蔵プレイヤー（`libmpv`）下部ステータスバーの詳細表示対応**:
  - PCRPlayer と同様に、チャンネル名・形式・ジャンル／詳細／コメント・リスナー／リレー数（`[L/R]`）・ビットレート／FPS／解像度・配信経過時間（`HH:mm:ss`）を下部ステータスバーへリアルタイム表示するようにしました。
  - PCP メタデータ未着時は YP カタログのジャンル／詳細／コメント／トラック／配信経過時間へフォールバックし、再生中の更新にも追従します。
  - ステータスバーのホバー時にチャンネル詳細全文を表示するツールチップを追加し、右側時間表示のクリックで配信経過時間と現在時刻を切り替え・永続化できるようにしました。
- **内蔵プレイヤー（`libmpv`）右上ウィンドウボタンのホバー判定改善**:
  - 枠なし表示・ミニプレイヤー時に、最小化／最大化／閉じるのオーバーレイボタンをウィンドウ全体のホバーではなく右上近接領域（`98×32px`）にカーソルを近づけた時のみ表示するようにしました。
- **内蔵プレイヤー（`libmpv`）ステータスバー・ツールチップ・枠なし切替の不具合修正**:
  - ComCtl32 v5.82 環境で `TTM_ADDTOOLW` が構造体サイズ不一致により失敗していた問題を修正し、ステータスバーのホバーツールチップが正常に登録・表示されるようにしました（`ToolInfo` の `TTTOOLINFOW_V2` 化と登録戻り値検証）。
  - YP の詳細欄（`Detail`）が空欄でジャンル／コメント等のみ設定されたチャンネルで、結合済み一覧文字列への誤フォールバックによるステータスバー／ツールチップ／外部プレイヤー XML の重複表示を修正しました。
  - YP 更新（分単位丸め）のたびに配信経過時間が最大 59 秒巻き戻る問題と、YP 取得から再生開始までの経過時間が欠落する問題を修正しました。
  - 追っかけ再生でも YP カタログ・稼働中 PCP 情報から下部ステータスバー詳細・ツールチップを表示できるようにしました。
  - 枠あり最大化状態から枠なし表示へ切り替えた際のウィンドウ位置・サイズ破綻と、枠なし／ミニプレイヤー／フルスクリーン解除直後の右上オーバーレイ表示更新漏れを修正しました。
  - ステータスバー時間表示の素早い連続クリック（`WM_LBUTTONDBLCLK`）でも表示切替が反応するように修正しました。

## [0.8.0] - 2026-12-19

- **モーダルダイアログ・配信設定・統合設定「通信」タブ・リレーツリーの Win32 UI／高 DPI／操作性を修正**:
  - 「録画ルール」「チャンネルフィルタ」モーダルダイアログで、オーナー描画ボタンの `WM_GETDLGCODE`（既定／非既定）と `Enter` キー操作に対応し、終了時の親ウィンドウ再有効化順序を修正して背面化を防止しました。テーマ切替の動的追従と `WM_DPICHANGED` 時の再配置・コンボ高さ再設定も追加しました。
  - 「配信設定」ウィンドウでコンボボックスフォーカス時の不要スクロールを解消し、ドロップダウン展開中のホイール／`Esc` キーをコンボ側へ委譲するようにしました。最小幅での公開 IPv4 欄の追従伸縮、無効入力欄の `WM_CTLCOLORSTATIC` 配色・枠線、テーマ切替時のステータス色動的解決、`DrawButton` のフォント復元保護も修正しました。
  - 統合設定「通信」タブでスマートリレーチェックボックスのレイアウト管理、フォーカス変化時の本文再描画、無効入力欄の `WM_CTLCOLORSTATIC` 配色を修正しました。
  - リレーツリー画面で高 DPI 切替時のコンボボックス項目高さ更新、テーマ切替時の見出し／サマリー再描画、詳細ペインの縦パディング調整（高さ 400px 以上で 118px）を適用しました。

- **FLV タグ境界アライメント・`Discontinuity` 再同期・UPnP IGD 複数デバイス探索・バックアップ復元パス検証を強化**:
  - `PcpFlvBootstrapRetention` の `_tagHeaderLength` リセット漏れと境界破損時の追跡継続を修正し、O(1) 残余スキップと `StreamID` 検証が正しく機能するようにしました。
  - `PcpHttpFlvPlaybackSession` / `PcpFlvClientStreamAligner` で `Discontinuity` 発生時の `_headerReady` 待機タイムアウト防止・既存クライアント再同期・分割到着 FLV ヘッダの誤判定防止を修正しました。
  - `UpnpIgdProtocol` で IGD 固有 `ST` を優先し、ユニキャスト応答でも複数ルートデバイス（DLNA 併設ルーター等）を収集して発見できるようにしました。ポート 0 URL の拒否と `UpnpIgdMappingBackend` の確定失敗時 `receipts` 解放も追加しました。
  - `NovaBackupArchive` でお気に入り別通知音パス・録画先・カスタム通知音パスの完全修飾パス／ADS／混在スラッシュ検証および警告生成時の正規化・スナップショット保存先警告を追加しました。

- **内蔵プレイヤー（`libmpv`）のメニュー ID 衝突・STA・セキュリティ・ライフサイクル競合を修正**:
  - 右クリックメニューの音声デバイス ID 領域（`MenuCmdAudioDeviceBase`）を `2300` 以降へ移動し、ジェスチャー設定等との ID 衝突を解消しました。
  - 内蔵プレイヤー専用スレッドを STA 初期化して `SHBrowseForFolderW` の契約を満たすようにし、`LibMpvScreenshotPaths.NormalizeCustomDirectory` で混在スラッシュ（`\/` / `/\`）・`GetFullPath` 後の UNC/デバイスパス・不正文字を拒否するように強化しました。
  - クリップボードコピー（`CF_DIB` 抽出時のギャップ詰め・切り詰め BMP 検証・`EmptyClipboard` 戻り値検証）、排他音声フォーカスの直列通知＆音量ボタン表示＆起動直後ミュート再適用、終了時のウィンドウ位置保存順序、`_stop` 破棄競合、`statsTask` 例外時の購読解除保証、非アクティブ BBS メニュー前面化、`Ctrl` 押下時ショートカット誤発火防止、最小化アクティブ化判定を修正しました。

- **内蔵プレイヤー再生開始時のループバック HTTP ストリームタイムアウト不具合を修正**:
  - `PcpHttpFlvPlaybackSession` / `PcpHttpFlvClientSink` に FLV タグ境界アライメントおよび再同期（`PcpFlvClientStreamAligner`）を追加し、途中参加や上流の途中チャンク開始で前タグの残骸バイト列がブートストラップ直後に混入して `libmpv timed out opening the loopback HTTP stream.` が発生する不具合を修正しました。
  - `LibMpvPlaybackPlayerLauncher` の初期統計ポーリング（`PollStatsAsync`）が `MPV_EVENT_FILE_LOADED` 完了まで待機するようにし、ストリームオープン中の不要な同期 `mpv_get_property` 競合を解消しました。

- **リレーツリー画面の下部詳細ペインおよび操作ボタンのデザイン統一**:
  - リレーツリー画面下部の選択ノード詳細エリア（`GenesisRelayTreeTabController.PaintDetails`）に、他タブと同じ `Panel` 背景＋1px `Border` 枠線のカード描画を適用し、先頭行を見出し色（`Text`）、2 行目以降を補足色（`SecondaryText`）で表示するようにしました。
  - 右上の「更新」「IP: 非表示」ボタンを 1px 枠線・中央揃え・ホバー／フォーカス／選択下線（IP 表示中）付きのモダン描画へ統一し、`WM_ERASEBKGND` 抑止とテーマ変更時の再描画を追加しました。

- **録画ルール・チャンネルフィルタダイアログのテーマ統一およびフィルタ下部ペインのデザイン修正**:
  - 「録画ルール」（`GenesisRecordingRuleEditorWindow`）および「チャンネルフィルタ」（`GenesisChannelFilterEditorWindow`）モーダルダイアログを、共通ヘルパー `GenesisGuiNextModalTheme` を用いてメイン画面と同一のダーク／ライト両テーマ対応デザイン（DWM タイトルバー、`Panel` 背景、1px フラット枠線＋統一高さ `24px` 入力ボックス、オーナー描画＆フラット矢印コンボボックス、テーマ対応チェックボックス、オーナー描画ボタン・アクティブタブ）へ統一しました。
  - メイン画面「フィルタ」タブの下部ペインにも `GenesisGuiNextRecordingLayout` / `GenesisGuiNextRecordingStyle` を適用し、パネル枠・上部区切り線・左詰めツールバーボタン（ホバー／フォーカス／UI フォント対応）・折り返しテキスト表示へ統一してデザイン崩れを修正しました。

- **配信設定ウィンドウのデザイン統一およびスクロール時のボタン白飛び修正**:
  - 別ウィンドウの「配信設定」（`GenesisGuiNextPublishingSettingsWindow`）において、スクロールバー（本体・コンボボックスドロップダウン）のテーマ適用、ライト／ダークテーマ即時追従、`WS_EX_CLIENTEDGE` を廃した 1px フラット枠線＋共通高さ `24px` の入力ボックスへデザインを統一しました。
  - 3 つのプルダウン（PCP公開モード・待受NIC / IPv4・YP Announce）もメイン画面と同じオーナー描画（`CBS_OWNERDRAWFIXED | CBS_HASSTRINGS`）・フラット枠線＋カスタム下向き矢印・統一高さへ揃え、ドロップダウン開閉やフォーカス切替・無効時の見た目を統一しました。
  - `WM_CTLCOLORBTN` / `WM_CTLCOLORLISTBOX` の追加、保存／キャンセルボタンの `WM_ERASEBKGND` 抑止、`WS_CLIPSIBLINGS` および枠線付きオーナー描画により、スクロール時に保存・キャンセルボタンが白飛びする不具合を修正しました。

- **統合設定画面の入力ボックス高さを全タブで統一**:
  - 再生・録画／保存先・通知・通信・YP の各タブで異なっていた入力ボックス高さ（22px / 24px / 26px / 28px）を共通高さ `24px`（`GenesisGuiNextSettingsLayout.InputHeight`、枠線込み視覚 26px）へ統一し、パス入力欄の右端・参照ボタン高さ・上下余白をはみ出しや重なりがないように調整しました。

- **内蔵プレイヤーのスレッド一覧・BBS 操作メニューを中央表示に改善**:
  - スレッドバーをクリックして開くスレッド一覧・BBS 操作ポップアップメニューについて、スレッドタイトルやレス一覧ホバーポップアップと同じくスレッドバーの水平中央（`TPM_CENTERALIGN`）に揃えて表示するようにしました（`LibMpvPlaybackWindowHost.ShowBbsThreadMenu`）。

- **内蔵プレイヤーの視聴体験・映像コントロールを強化**:
  - **A/V 音ズレ補正**: `A` / `Shift+A` キーおよび映像右クリックメニュー「音量 → 音ズレ補正」から ±50ms 刻み（±5,000ms）の音声遅延微調整・リセットに対応しました（`LibMpvAudioDelay` / `LibMpvPlaybackClient.SetAudioDelay`）。
  - **アスペクト比・ズーム・黒帯クロップ切替**: 映像右クリックメニュー「映像表示」および `G`（アスペクト比：自動 / 16:9 / 4:3 / 21:9 / 1:1）・`K`（黒帯カット `panscan`）・`Z` / `Shift+Z`（ズーム拡大／縮小）・`0`（リセット）キーに対応しました（`LibMpvVideoTransform`）。
  - **ハードウェアデコード（`hwdec`）切替**: 「映像表示 → ハードウェアデコード」から `auto-safe` / `auto-copy` / `d3d11va` / `no` を再生中に即時切り替えられるようにし、`embedded-player-window.json` へ永続化しました（`LibMpvHardwareDecodeModes`）。
  - **スナップショットのクリップボードコピー＆保存先設定**: `Shift+S` キーおよび「スナップショット → クリップボードにコピー」で映像フレームを Win32 `CF_DIB` 画像としてクリップボードへ直接コピーできるようにし、保存先フォルダの変更・既定復元・パス検証（UNC／デバイスパス／ADS 拒否、バックアップ復元時検証含む）を追加しました（`LibMpvClipboardImageHelper` / `LibMpvScreenshotPaths`）。
  - **複数窓視聴時の排他音声フォーカス**: 「音量 → アクティブ窓以外を自動ミュート」を有効にすると、アクティブなプレイヤー窓以外の音声を自動で一時ミュートし、窓の切替・終了・無効化時に自動復帰するようにしました（`LibMpvExclusiveAudioFocusCoordinator`）。

- **UPnP IGD ポート自動開放の実機ルーター互換性を強化**:
  - SSDP 探索（`UpnpIgdProtocol`）において、従来の `upnp:rootdevice` に加えて `InternetGatewayDevice:2` / `InternetGatewayDevice:1` の検索ターゲット（`ST`）を送信・受理するようにし、マルチキャスト時の短時間ドレイン待機および応答ステータス行（`HTTP/1.0 200` 等）・LF 改行・`USN`（`uuid:` 大文字小文字）への対応を追加しました。
  - デバイス説明 XML（`URLBase` 空要素・前後空白／改行・名前空間省略 `<root>`）および SOAP レスポンス（名前空間省略要素・`GetSpecificPortMappingEntryResponse` の値前後空白）の許容範囲を広げ、セキュリティ検証（ゲートウェイ IPv4 限定・XXE/SSRF 拒否）を維持したまま家庭用ルーター実機との互換性を向上させました（`UpnpIgdProtocol` / `UpnpIgdMappingBackend`）。
  - [README.md](README.md) と [ROADMAP.md](ROADMAP.md) のポート自動開放表記を「UPnP IGD / NAT-PMP」対応へ更新しました。

## [0.7.3] - 2026-12-16

- **ライトモード／ダークモード／システム設定追従テーマに対応**:
  - 統合設定に「外観」カテゴリを新設し、「ダーク（既定）」「ライト」「システム設定に追従」の 3 モードをアプリ再起動なしで即座に切り替えられるようにしました（`settings.json` への自動保存および設定バックアップ／復元時の即時反映対応）。
  - メイン画面（サイドバー・上部バー・チャンネル一覧・詳細カード・リレーツリー・録画・配信・統合設定）、タイトルバー（DWM）・スクロールバー、および各種サブダイアログをライト／ダーク両テーマの視認性に合わせた配色へ統一しました。
  - 内蔵プレイヤーの BBS 領域（BBS ポップアップ／サイドパネル・アンカープレビュー・スクロールバー・スレッドバー・書き込み欄・送信ボタン）も選択中のテーマへリアルタイムに追従するようにしました。

- **セキュリティ強化（ローカル HTTP / YP / バックアップ・インポート / RTMP 取り込み）**:
  - OBS オーバーレイ HTTP / SSE サーバー（`PublishingOverlayHttpServer`）および追っかけ再生 HTTP ホスト（`RecordingTimeshiftHttpHost`）に `Host` / `Origin` / `Sec-Fetch-Site` ヘッダ検証とヘッダ読取タイムアウトを適用し、DNS リバインディングおよびクロスオリジン接続によるリソース占有を防止しました。
  - Yellow Pages（YP）取得の初回接続時にも公開ホストからの DNS 解決先がローカル／プライベート IP にならないよう制限を適用し、SSRF 対策を強化しました。
  - 設定バックアップ ZIP 復元・PeCaRecorder インポート・プレイヤー／通知音パス検証で UNC／デバイスパス・代替データストリーム（ADS）を拒否し、バックアップ復元時に外部プレイヤー・`libmpv` パスが含まれる場合は確認ダイアログで明示的に警告するようにしました。
  - ローカル OBS RTMP 取り込みのストリームキーを固定値からプロファイル単位の暗号論的ランダム生成・永続化（`publishing-stream-key.txt`）へ変更し、SemVer プレリリース検証や BBS 正規表現タイムアウトも強化しました。

- **上部検索ボックスのキャレット（カーソル）はみ出し修正**:
  - 上部ツールバーの検索入力欄（`GenesisChannelSearchBoxBridge`）において、`WM_NCCALCSIZE` による非クライアント枠・上下余白の分離とフォントメトリクスに基づくカスタムモノクロキャレット描画を適用し、キャレットが上枠線を突き抜けて飛び出す表示不具合を修正しました。

- **統合設定「バックアップ」タブのレイアウト崩れ修正**:
  - `GenesisGuiNextSettingsLayout` における「バックアップ / 復元」の説明文・登録数サマリー・ステータス欄の高さおよび「PeCaRecorder からインポート…」ボタン幅を見直し、テキストの途中切れ・コントロール同士の重なり・ボタン文字の省略を解消しました。

## [0.7.0] - 2026-12-13

- **視聴履歴・お気に入りグループ化およびチャンネル別通知音カスタマイズ機能を追加**:
  - お気に入りチャンネルにグループ名（最大 40 文字）とチャンネル別の通知音ファイルパス（WAV）を設定・永続化（`favorites.json`）できるようにし、カタログ更新時の引き継ぎ・グループ名での検索・お気に入りタブ上のグループ絞り込みドロップダウン／右クリックメニュー設定に対応しました（`GenesisFavoriteChannels` / `GenesisFavoriteGroupDialog`）。
  - チャンネル別通知音が設定されたお気に入りが新着通知に含まれる場合、グローバル通知音より優先して再生し、同時新着時は個別通知音付きお気に入りの音を優先して 1 サイクル 1 回再生するようにしました（`GenesisChannelNotifications` / `GenesisChannelNotificationPublisher`）。
  - 再生開始成功時に視聴履歴を自動記録・永続化（`watch-history.json`、最大 100 件・再視聴回数カウント）し、視聴中タブ上部の「視聴中 / 視聴履歴」切替・配信中履歴のワンクリック再視聴・右クリックからの個別削除および全履歴クリアに対応しました（`GenesisWatchHistory` / `GenesisGuiNextTabsViewModel` / `GenesisGuiNextAppShellBridge`）。

- **アプリ内ワンクリック自動更新（SHA-256 検証付き）機能を追加**:
  - 統合設定の「更新」画面に「ダウンロードして更新」ボタンを追加し、GitHub Releases の最新インストーラー（またはポータブル ZIP）と `SHA256SUMS.txt` を取得・ダウンロード進捗表示・SHA-256 整合性検証（定数時間比較）したうえで、確認後にインストーラーを起動して PeerCast-Nova を安全に終了できるようにしました（`NovaReleaseUpdater` / `NovaReleaseUpdateChecker` / `GenesisIntegratedSettingsController`）。
  - 承認済み GitHub リリース／CDN ホストへの HTTPS リダイレクト検証・サイズ上限チェック・ファイル名サニタイズを行い、ハッシュ不一致や未承認リダイレクト時は一時ファイルを即破棄して起動をブロックします。

- **OBS ブラウザソース向けオーバーレイ出力機能を追加**:
  - ループバック（`127.0.0.1`）専用の軽量 HTTP / SSE（Server-Sent Events）サーバーを内蔵し、OBS の「ブラウザ」ソースに URL を登録するだけで視聴者数・リレー数・実効ビットレート・配信経過時間・配信ステータスおよびコンタクト URL の最新 BBS コメントをリアルタイム表示・背景透過出力できるようにしました（`PublishingOverlayHttpServer` / `PublishingOverlayController` / `ObsPublishOverlaySnapshot`）。
  - 統合（ステータス＋コメント）／ステータスバー／BBS コメント欄の 3 種類の専用 URL、ダーク（透過）・ライト（透過）・コンパクトの 3 テーマ、内蔵プレイヤーと共通の NG ワード／NG ID フィルタ自動適用に対応し、配信タブ下部の「OBS オーバーレイ…」ボタンから有効化・URL コピー・テーマ切替・ブラウザプレビューを行えます。

- **内蔵プレイヤー BBS 機能（ポップアップ／サイドパネル／コメント OSD）を強化**:
  - レスクリックでの `>>番号` 自動引用挿入（書き込み欄への追記とフォーカス移動）、本文内アンカー（`>>123` 等）のホバー／クリック／右クリックメニューによるインライン参照プレビュー表示、本文内 `http`/`https`/`ttp` URL のクリック・メニュー起動に対応しました（`BbsPostTextAnalyzer` / `LibMpvPlaybackBbsPopup`）。
  - スレッドが 950 レス以上に達した際、板スレッド一覧から次スレ候補を自動検出し、スレッドバーの `[次スレあり]` 表示・OSD 通知・右クリックメニューからのワンクリック移動ができるようにしました（`BbsNextThreadDetector` / `PlaybackBbsSession`）。
  - 右クリックメニューおよび NG 管理サブメニューから簡易 NG ワード／NG ID を登録・解除できるようにし、BBS 一覧・アンカープレビュー・映像上コメント OSD のすべてから非表示化するとともに `embedded-player-window.json` へ永続化しました（`BbsNgFilter` / `LibMpvPlaybackWindowState`）。

- **録画／追っかけ再生からの無劣化 MP4 クリップ切り出し（区間トリミング）機能を追加**:
  - 内蔵 `libmpv` プレイヤーでの録画ファイル再生・追っかけ再生中に、`I` キー（開始点）・`O` キー（終了点）・`E` キー（無劣化 MP4 書き出し）・`X` キー（クリア）および映像右クリックメニュー「クリップ切り出し (無劣化 MP4)」から、指定区間を再エンコードなしで高速に切り出せるようにしました（シークバー上の区間ハイライト表示・OSD 通知対応）。
  - コアのリマキサー（`FlvToMp4Remuxer.RemuxFileAsync` / `RemuxStreamAsync`）に `FlvToMp4TrimRange` 区間指定オーバーロードを追加し、開始点直前のキーフレームへの自動スナップと Classic／Enhanced FLV 全コーデックの無劣化トリミングに対応しました。
  - タイムシフト保管中の録画から切り出したクリップは自動的に親の通常録画フォルダーへ保存し、タイムシフト自動削除で消えないよう保護します。

- **配信中のチャンネル情報リアルタイム更新を強化**:
  - 配信中にチャンネル名・ジャンル・概要・コメント・コンタクト URL・申告ビットレートを保存した際、YP トラッカーおよび新規接続ピアだけでなく、**すでに接続中の下流 PCP ピア**へも最新の `CHAN` メタデータをリアルタイムで送信するようにしました（`PcpLiveMetadataState` / `PcpDownstreamChildSession`）。
  - 配信タブおよび配信設定ウィンドウの UI において、配信中は「配信中を編集」「保存して反映」などの即時反映表示と保存結果メッセージを分かりやすく案内するように改善しました。

- **無劣化 MP4 変換（および録画完了後の自動 MP4 変換）の Enhanced FLV 対応**:
  - 純 C# FLV → MP4 リマキサー（`FlvToMp4Remuxer`）および解像度パーサー（`HevcSpsParser` / `Av1ConfigParser`）を拡張し、Enhanced RTMP v2 / Enhanced FLV 形式で録画された HEVC（`hvc1`）・AV1（`av01`）・VP9（`vp09`）・VVC（`vvc1`）・Opus（`Opus`）・FLAC（`fLaC`）・Enhanced AVC/AAC/MP3 の無劣化 MP4 リマックスに対応しました（FFmpeg 不要・従来の H.264/AVC + AAC/MP3 互換維持）。

## [0.6.0] - 2026-12-12

- **自局配信チャンネルの再生・録画時に配信が停止・YP から消失する不具合と、YP サーバー側の一時 TCP 切断時の自動再接続を修正**:
  - 同一 PeerCast-Nova 上で配信中の自局チャンネルを視聴・録画しようとした際、`Broadcast` オーナーが `Viewing` オーナーで上書き（`Retired` 化）されないよう保護し、配信中のチャンネルでは外部経路へ折り返さず自局配信ホスト（`ObsPublishChannelHost`）のファンアウトへ直接接続してローカル再生・録画できるよう改善しました。
  - YP トラッカーが `QUIT` なしで TCP EOF（`UnexpectedEndOfStream`）切断した場合に、プロトコルエラーとして再接続を打ち切らず一時的な通信切断として自動再接続するよう修正しました（`PcpAnnounceWorker`）。

- **Enhanced RTMP v2 に対応（PeerCastStation 9.0.0 互換）**:
  - ローカル RTMP 配信待受（`ObsRtmpProtocolSession` / `ObsFlvPublishingSession`）で `connect` コマンドの `fourCcList`・`videoFourCcInfoMap`・`audioFourCcInfoMap`・`capsEx` ネゴシエーションに対応し、HEVC（`hvc1`）・AV1（`av01`）・VP9（`vp09`）・VP8（`vp08`）・VVC（`vvc1`）や Opus・FLAC（`fLaC`）・AC-3（`ac-3`）・E-AC-3（`ec-3`）・MP3（`.mp3`）・ExAAC（`mp4a`）、`VideoPacketType.Metadata`、`AudioPacketType.MultichannelConfig`、`ModEx`（`TimestampOffsetNano` 等）、`Multitrack` の配信を受理できるようになりました（従来の Classic AVC/AAC 配信との互換性を維持）。
  - HTTP-FLV 再生ブートストラップ保持（`PcpFlvBootstrapRetention` / `PcpHttpFlvPlaybackHost`）および録画・追っかけ再生パイプライン（`FlvRecordingDecodableStartStream` / `FlvRecordingTimestampNormalizingStream` / `RecordingLiveFileHandle`）でも Enhanced FLV のシーケンスヘッダ・映像メタデータ・マルチチャンネル設定・キーフレーム判定に対応しました。

- **設定画面「YP」タブの登録済み YP 一覧がウィンドウ高さに応じて下方向へ広がるよう改善**:
  - 登録済み YP 一覧（`_ypList`）と「有効（保存時に反映）」チェックボックスをカード下端に合わせて縦方向へ動的配置するよう変更し、ウィンドウが大きいときに一度に表示できる YP 件数が増えるようにしました。

- **コンボボックス（YP フィルタ・リレーツリー・配信詳細設定）のドロップダウンリスト縦スクロールバーへダークテーマを適用**:
  - `GetComboBoxInfo` で取得した内部ドロップダウンリスト（`ComboLBox`）へ `DarkMode_Explorer` を適用し、メイン画面の他のコントロールと統一されたダークスクロールバーが表示されるよう改善しました（ハイコントラスト時はシステム既定を維持）。

## [0.5.3] - 2026-12-10

- **配信タブ「詳細設定（編集中）」ペインのボタン白抜け・スクロールバー操作不能・画面チラつきを修正**:
  - スクロール可能な配信設定ペインで `WM_NCHITTEST` 等を既定処理へ通してスクロールバーのドラッグ・マウスホイール操作を有効化し、ペイン内の「NATから自動入力」「登録YPから選択…」ボタンの `WM_DRAWITEM` / `WM_CTLCOLOR*` 描画漏れによる白抜けを解消しました。
  - 再配置の無変化スキップ・`MoveWindow` の再描画抑制＋単一パス `RedrawWindow` 化および二重配置の解消により、入力・ホバー・ステータス更新時のチラつきを抑止しました。

- **内蔵プレイヤーの最大化中からミニプレイヤー切替／終了時に通常ウィンドウサイズが上書きされる不具合を修正**:
  - 最大化状態からミニプレイヤーへ切り替える際、最大化解除後の通常矩形を取得してから保存するように変更し、`embedded-player-window.json` の通常ウィンドウサイズが最大化サイズで上書きされないよう修正しました（最大化中・最小化中の終了時も保護）。
- **配信プリセット名入力ダイアログのキーボード操作およびダークテーマ対応を改善**:
  - `IsDialogMessageW` ベースの標準モーダルメッセージループへ変更して `Tab` / `Shift+Tab` フォーカス移動やボタン選択時の `Enter` / `Esc` 操作を改善し、非ハイコントラスト環境向けのダークテーマ配色・タイトルバーを適用しました。

## [0.5.2] - 2026-12-09

- **共有 PCP 再生オーナーの退避・切替中に発生しうる再アタッチ競合を修正**:
  - 同一チャンネルの共有 PCP オーナー（`GenesisSharedPcpPlaybackRuntime`）が退避・破棄されるタイミングと新規再生コンシューマーのアタッチ処理が重なった際に、`ObjectDisposedException` で失敗せず古いオーナーを安全にスキップして再接続できるようにしました。
- **内蔵プレイヤーのミニプレイヤー復帰時に最大化状態を復元するよう修正**:
  - 通常表示で最大化（`IsZoomed`）している状態からミニプレイヤーへ切り替えて復帰した際に、最大化解除時の通常矩形を保持したうえで最大化状態へ戻るよう修正しました。

- **設定の一括 ZIP バックアップ／復元で配信プリセット（`publishing-presets.json`）に対応し、PCP 停止キャンセル時の終了理由判定を修正**:
  - 設定のバックアップ／復元 ZIP に `publishing-presets.json` を含め、エクスポート・厳格検証・復元・ロールバックおよびサマリー件数表示に対応しました（旧形式バックアップ ZIP の互換復元も維持）。
  - `PcpDownstreamChildSession` で停止キャンセルとファンアウト終了が競合した際に、`WriteFailed` ではなく `Stopped` と判定するよう修正しました。

- **タスクトレイ収納時および Windows 通知に PeerCast Nova のアプリアイコンを表示するよう修正**:
  - タスクトレイ常駐・最小化トレイ収納（`GenesisSystemTrayBridge`）およびチャンネル開始の Windows 通知（`SystemGenesisChannelNotificationPresenter`）において、Windows 標準の汎用アイコン（`IDI_APPLICATION`）ではなく `Nova.App` に埋め込まれたアプリアイコン（`Nova.ico`）を抽出・表示するようにしました。

## [0.5.1] - 2026-12-08

- **配信タブに配信プリセット機能を追加**:
  - 配信タブの「基本設定」カード右上に「プリセット ▾」メニューを追加し、チャンネル名・ジャンル・詳細・コメント・Contact URL・ビットレート・YP アナウンス設定の組み合わせを名前付きプリセット（最大 64 件、`publishing-presets.json`）として保存・ワンクリック切替・上書き・削除できるようにしました。
  - プリセット適用時は LAN/WAN のネットワーク設定（NIC・IP・ポート）を維持し、WAN 無効時は YP アナウンスを誤って有効化しないよう安全に反映します。

- **内蔵プレイヤーのミニプレイヤー（PiP 風小窓）モードを追加**:
  - 内蔵 `libmpv` プレイヤーの映像右クリックメニュー／`P` キー／マウスジェスチャー（ミドルクリック等）から、枠なし・最前面固定・映像全面表示のコンパクトなミニプレイヤーモードへワンタッチで切り替えられるようにしました（`P` / `Esc` / 映像ダブルクリック / 右上ホバーの復帰ボタンで元のウィンドウ位置・サイズ・状態へ復帰）。
  - ミニプレイヤー時の位置・サイズを通常表示とは独立して記憶し（`embedded-player-window.json`）、初回表示時は画面右下隅へ自動配置します。ミニプレイヤー中も映像ドラッグによる移動・画面端スナップ・四辺ドラッグによるリサイズに対応しています。

## [0.5.0] - 2026-12-08

- **クラシック表示（Classic モード）の廃止と Modern UI・統合設定への一本化**:
  - クラシック表示（Classic レイアウト・Classic 描画パス・`NovaGuiMode`・`GenesisAppearanceSettings`・ライブ切替機構）および旧別ウィンドウ設定経路（「従来の設定を開く…」メニュー・各旧設定ウィンドウ）を廃止し、Modern UI と統合設定画面へ一本化しました（Windows ハイコントラストモードへの配慮は維持）。
  - 統合設定画面の「一般」タブを廃止して「再生」を先頭カテゴリとし、末尾に「更新」タブ（GitHub Releases の更新確認・配布ページ導線）を新設しました。
  - 既存のローカル `settings.json` や過去のバックアップ ZIP に古い `"GuiMode": "Classic"` 指定が残っていても、読み込み・復元時に例外やエラーにせず安全に無視します。

- **チャンネル名・詳細の省略時マウスオーバーツールチップ表示**:
  - チャンネル一覧（チャンネル名・詳細列）および詳細ペイン（チャンネル名・詳細）において、テキストが表示領域に収まらず省略・切り詰められている場合のみ、マウスオーバーで全文をツールチップ表示するようにしました（Modern / Classic モード両対応、マルチモニタ・DPI スケーリング対応）。

- **スクロールバーのダークテーマ対応および内蔵プレイヤー BBS パネルの配色・幅調整**:
  - メイン画面の Modern（ダーク）モードにおいて、`ListView`・リレーツリー `TreeView`・スクロール可能なダーク背景コントロールへ `SetWindowTheme(hwnd, "DarkMode_Explorer", null)` を適用し、クラシック明灰スクロールバーの露出を解消しました（ヘッダのカスタム描画および Classic モードの既存外観は維持）。
  - 内蔵プレイヤー BBS パネル（`LibMpvPlaybackBbsPopup`）のスクロールバーを幅 4px・最小つまみ高さ 24px・低彩度スレートネイビー配色（つまみ `#2E4D66` / トラック `#132638`）へ調整しました。

## [0.4.2] - 2026-12-07

- **セキュリティ境界の強化（DNS リバインディング・SSRF・応答サイズ上限・録画外部再生ガード）**:
  - `PcpHttpFlvPlaybackHost` に `Host` / `Origin` ヘッダ検証を追加し、`Origin` 付きリクエストの全面拒否および待受ポート一致のループバック `Host` 限定（`127.0.0.1` / `localhost` / `[::1]`、HTTP/1.0 等の `Host` 省略互換は維持）により DNS リバインディングを防止しました。
  - `PlaybackBbsClient` で `SocketsHttpHandler.AllowAutoRedirect` を無効化し、許可 BBS ホスト（`jbbs.shitaraba.net` / `jbbs.livedoor.jp` / `bbs.jpnkn.com`）間かつ HTTPS→HTTP 非ダウングレードのみを手動追従（最大 5 回）するよう制限し、全取得・投稿パスに `HttpCompletionOption.ResponseHeadersRead`＋最大 4 MiB のストリーミング応答サイズ上限を導入しました。
  - `GenesisRecordingFileContextActions` の `PlayFile` および `SystemGenesisRecordingFileContextEffects.PlayFile` に二重のパス検証を追加し、UNC／デバイスパス・相対パス・代替データストリームおよび許可動画拡張子（`.flv` / `.mp4` / `.mkv` / `.ts` / `.wmv`）以外の外部起動を拒否するよう強化しました。
  - `SystemPeerCastIndexTextSource` で公開ホスト YP からのリダイレクト時に HTTPS→HTTP ダウングレードおよびループバック／プライベート／リンクローカル等制限アドレス（接続時の DNS 解決先検証を含む）への遷移を拒否するよう強化しました（明示設定されたローカル YP プロキシの直接指定は引き続き動作します）。

- **自動ポート開放（UPnP IGD / NAT-PMP）の家庭用ルーター互換性・耐障害性を改善**:
  - `UpnpIgdMappingBackend` の所有権確認用 `NewPortMappingDescription` を 17 文字（`"Nova-" + 12 桁 hex`）へ短縮し、文字数上限が厳しい家庭用ルーターでの切り捨てによる `OwnershipUnconfirmed` を防止しました。また、`NewEnabled` の大文字小文字非区別判定（`"1"` / `"true"` / `"TRUE"` 等）、操作全体予算の 6 秒化、および `GetExternalIPAddress` のベストエフォート取得の独立 1 秒予算分離を実施しました。
  - `UpnpIgdProtocol` で `EXT:` / `CACHE-CONTROL:` 等の非重要 SSDP ヘッダ重複（および重要ヘッダの同一値重複）を許容しつつ `LOCATION` / `ST` / `USN` の異値重複は引き続き拒否するよう改善し、SOAP Fault 解析で `soap:detail` や無名前空間の `UPnPError` / `errorCode` を許容して 714 / 725 等のエラーコードを抽出できるようにしました。
  - `NatPortMappingRuntime` の定期ポンプがネットワーク取得等の一時例外で停止せず警告ログ記録後に次サイクルへ継続するよう修正し、`NatPortMappingManager` の遅延結果観測タスク（`RetainLateObservationAsync`）を `BackgroundTaskRunner.Observe` で監視保護しました。
  - `NatPmpMappingBackend` で RFC 6886 Section 3.5 準拠の 8 バイトエラー応答を受理し、不要なリトライを行わず即座に `Rejected` として処理するようにしました。

- **配信機能（RTMP / FLV / YP アナウンス / 配信ホスト）の安定性・長時間配信・自動復旧を改善**:
  - `ObsFlvPublishingSession` に有界な単一トラック事前バッファ（既定最大 64 パケット / 1 MiB / 1500 ms・終了時自動確定）を導入し、OBS の音声・映像エンコーダ初期化ズレによる `CodecReplacement` 強制切断を解消しました（単一トラック配信および確定後の途中コーデック変更拒否は維持）。
  - `PublishingAnnounceIntegration` で DNS 解決をバックオフ付き再接続ループ内へ移し、初回の一時的な DNS 失敗および YP の `TrackerQuit` 切断から自動的に復旧するよう修正しました（`Banned` / `Protocol` / `Cancelled` は非再接続を維持）。
  - `ObsPublishChannelHost` の `PublishingStatus` が配信停止後に `ReportExternalReachability` を再報告したり停止済みリレーの `RelayEndPoint` 参照で例外を送出しないよう修正し、`DisposeCoreAsync` の強制キャンセルタスク待機を null 安全化しました。
  - `RtmpChunkReader` の拡張タイムスタンプ一致検証を継続チャンク（`continuing == true`）のみに限定し、配信時間 4 時間 39 分（`0xFFFFFF` ms）超過後の新規 `format == 3` メッセージを正常に読み取れるよう修正しました。

## [0.4.1] - 2026-12-07

- **チャンネルフィルタ評価の正規表現キャッシュ導入および PeCaRecorder インポーター堅牢化**:
  - `GenesisChannelFilterEvaluator` にパターン＋大文字小文字設定単位の有界 `Regex` キャッシュ（上限 256 件、200ms タイムアウト維持）を導入し、長大正規表現の毎回生成コストを削減しました。
  - PeCaRecorder インポーターの YP URL 正規化で全角空白＋`/` の除去と中間空白残存 URL の明示拒否を追加し、外部プレイヤー引数（`wsArg`）の空白区切りトークン検証と [PeCaRecorderIniReader.cs](src/Nova.Core/Import/PeCaRecorderIniReader.cs) / [PeCaRecorderFilterIniReader.cs](src/Nova.Core/Import/PeCaRecorderFilterIniReader.cs) への責務分割を実施しました。

## [0.4.0] - 2026-12-07

- **PeCaRecorder（`PeCaRecorder.ini` / `Filter.ini`）からの設定インポーターを追加**:
  - モダン設定画面の「バックアップ」タブおよび従来設定メニューに「PeCaRecorder からインポート…」導線とウィザードダイアログを追加しました。フォルダ選択による自動検出（`Visual.ini` は意図的に非対象）または個別ファイル選択に対応し、CP932（Shift_JIS）デコード、Win32 `WritePrivateProfileStruct` チェックサム検証・`COLORREF` 変換、不正 URL・未存在パス・不正正規表現の隔離、ドライランプレビュー、既存設定を壊さない冪等マージ（重複スキップ）、適用前の自動 ZIP バックアップ生成を行います。

- **投げっぱなし非同期処理の例外監視・ログ出力を統一**:
  - `BackgroundTaskRunner.Observe`（`Task` / `ValueTask` 対応）を追加し、配信タブ・設定画面・ネットワーク層・メニュー・シェルの未保護なバックグラウンド非同期呼び出しおよび破棄処理の未観測例外を共通の警告ログ出力へ統一しました。
  - インライン配信設定保存（`SaveInlineAsync`）やコンテキストメニュー・設定メニューの例外捕捉漏れ／無言握り潰し箇所にログ記録を追加しました。

- **外観設定・録画保存先設定の保存処理を非同期化**:
  - 統合設定画面および従来の設定ウィンドウにおいて、外観設定（表示モード）と録画・保存先設定（保存先パス・タイムシフト・自動 MP4 変換）の永続化時に UI スレッド上で完了を同期的に待っていた処理を非同期化し、保存中の操作ガードと安全なバックグラウンド直列化を追加しました。

- **非同期処理の完了保証・診断ログ強化・設定ファイル原子的書き込みの統一**:
  - 内蔵 `libmpv` プレイヤーの掲示板投稿・更新や設定画面の更新確認／libmpv 自動導入／バックアップ操作などのバックグラウンド処理を共通ランナー（`BackgroundTaskRunner`）へ集約し、例外発生時にも UI 状態（「投稿中…」「確認中…」等）が固まらずに復帰するよう修正しました。
  - UPnP IGD 探索／外部 IP 取得、ポート開放確認プローブ、バックアップ検証・一時ファイル掃除に `LogLevel.Debug` ログを追加し、失敗原因を追跡しやすくしました。
  - ウィンドウ配置保存（`GenesisMainWindowPlacementStore`）を含む各設定・状態ファイルの保存処理を共通の原子的書き込みヘルパー（`AtomicFileWriter`）へ統一しました。

- **設定・YP・お気に入り・NG・フィルタ・録画ルール・チャンネル別音量記憶の一括バックアップ／復元（ZIP）**: モダン設定画面に「バックアップ」タブを新設し、従来の設定メニューにもエクスポート／インポート項目を追加しました。各種設定・YP・お気に入り・NG・フィルタ・録画ルール・配信設定・内蔵プレイヤーのチャンネル別音量記憶（`embedded-player-window.json`）を 1 つの ZIP ファイルへエクスポートおよび上書き復元できます（配信者 ID や録画履歴は除外）。復元時は事前検証（Zip Slip・サイズ上限・スキーマ検証）と直前状態の自動退避（`backups/auto-before-restore-*.zip`）および失敗時ロールバックを行い、主要項目は即時反映して再起動が必要な項目のみ案内します。

- **モダン設定画面の文字切れ・重なりを修正**: 統合設定画面の「録画・保存先設定」「通知設定」「再生設定」において、2 行説明文の下部が見切れる問題、および録画設定のタイムシフトラベル（「タイムシフト保持(時間)」「タイムシフト上限(GB)」）や自動 MP4 変換チェックボックスが省略・重複表示されるレイアウト不具合を修正しました。
- **録画完了後の自動 MP4 変換（無劣化リマックス）**: 設定画面（モダン・クラシック両方の「録画・保存先設定」）に「録画完了後に自動で MP4 に変換する（無劣化）」および「MP4 変換後に元の FLV ファイルを削除する」オプションを追加しました。有効時は手動・自動録画の完了後に純 C# リマキサーでバックグラウンド変換を実行し、元 FLV 削除有効時でも変換先 MP4 の存在・非空確認に加えて録画中／再生中ファイル・リパースポイントを安全に保護します。
- **リレーツリーの観測ピアが時間経過で消える不具合を修正**: リレーツリー表示用の観測ピア（`ReportedPeer` / `HOST` 観測情報）が 15 分経過後に自動削除され「観測ピア 0」になってしまう問題を修正し、チャンネル稼働中（セッション終了まで）は最大 256 件の LRU 上限内で保持し続けるようにしました（スマートリレー接続候補・リファラル用の鮮度期限は従来どおり 15 分を維持します）。

## [0.3.3] - 2026-12-05

- **内蔵プレイヤーの「掲示板を横に常に表示」サイドパネル**: 掲示板対応チャンネルを内蔵 `libmpv` プレイヤーで視聴中、映像右クリックメニュー／スレッドバーメニュー／`C` キーから掲示板（スレッドバー・レス一覧・書き込み欄）をプレイヤー右側へ常時表示するサイドパネルのオン／オフを切り替えられるようにしました。境界スプリッターのドラッグによる幅調整（240〜640px）および表示状態・幅の永続化（`embedded-player-window.json`）に対応しています（#57）。
- **録画ファイルの無劣化 MP4 変換（リマックス）**: 外部ツール（FFmpeg 等）不要の純 C# H.264 SPS パーサーおよび FastStart 対応 FLV → MP4 リマキサー（`AvcSpsParser` / `FlvToMp4Remuxer`、H.264 + AAC/MP3、64bit `co64` 自動切替、録画中断ファイルの末尾耐性、`.partial` アトミック書き出し）を追加しました。録画ライブラリおよび録画履歴の右クリックメニューから「MP4 に変換（無劣化）」を実行でき、変換後の `.mp4` ファイルも録画ライブラリ一覧認識・タイムシフト管理・内蔵 `libmpv` プレイヤー再生に対応しました（#56）。
- **内蔵プレイヤーのチャンネル別音量記憶 ＆ リアルタイム音量自動調整（ラウドネス正規化）**: 視聴チャンネルごとに音量を自動記憶・復元する機能（最大 256 件・LRU 管理、`embedded-player-window.json` 永続化、有効/無効切替および個別解除・全クリア）と、libmpv の FFmpeg `dynaudnorm` フィルタを用いたリアルタイム音量自動調整（オフ／標準／強め、再生中即時切替、ショートカットキー `N`、ステータスバーバッジ表示）を追加しました（#55）。
- **お気に入り・NG フィルタおよび左ペイン「NG」「フィルタ」の追加**: PeCaRecorder 準拠のチャンネルフィルタ機能（基本検索／AND 検索／NOT 検索、正規表現・大文字小文字区別、全 15 対象フィールド指定、ビットレート／リスナー／リレー／配信時間／新着条件、文字色・背景色カスタマイズ、フィルタソート、通知抑止）および手動 NG 登録・解除（`ng-channels.json` / `channel-filters.json`）、左ペイン「NG」「フィルタ」タブ、チャンネル右クリックメニューからの NG 切替・フィルタ作成を追加しました（#54）。
- **ドキュメント整備**: `README.md` において通常の視聴・録画・配信では FFmpeg の別途導入が不要であることを明記し、外部ランタイムの案内を整理しました（#53）。
- **初回起動時の既定表示モード変更**: 新規利用時（`settings.json` 未作成時および表示モード未設定・不正値フォールバック時）の既定表示モードをクラシック表示からモダン表示（`Modern`）に変更しました。既存の `settings.json` で明示的に `Classic` を設定している場合はそのまま維持されます（#52）。

## [0.3.0] - 2026-12-03

- **録画中チャンネルの追っかけ再生（Step 1）**: 内蔵 `libmpv` プレイヤーによる録画中ファイルのリアルタイム追っかけ再生（頭出し・一時停止/再開・シークバー・倍速切替・最新位置 `LIVE` ジャンプ、`Home` / `End` キー・右クリックメニュー対応）およびチャンネルカード／録画タブ下部／クラシック配置／右クリックメニューへの「追っかけ再生」導線を追加しました（#48）。
- **掲示板コメント OSD 表示の修正と切替**: 内蔵プレイヤーの掲示板コメント OSD に `expand-properties` を適用して画面左下への装飾表示を修正し、スレッドバーメニューおよび映像右クリックメニューからのオン／オフ切替（設定永続化）を追加しました（#48）。
- **タイムシフト管理と録画ファイル内蔵再生（Step 2）**: 録画ルールごとの保管方法（通常保存／タイムシフト保管）、タイムシフト保持期間（時間）・最大合計容量（GB）ポリシー設定（モダン／クラシック設定画面）、`Timeshift` サブフォルダー分離による安全な自動削除（通常保存・録画中・再生中・`.partial`・リパースポイントを保護）、右クリックメニューからの「永久保存に昇格」、および録画ライブラリ／履歴からの内蔵 `libmpv` 見逃し再生（右クリック・ダブルクリック対応）を追加しました（#49）。
- **録画ライブラリの整理機能**: 録画ライブラリ行の右クリックメニューに「ライブラリから削除」（実ファイルを残したまま一覧から除外・再起動後も維持、「見つかりません」行も整理可能）を追加しました（#50）。
- **ドキュメント整備**: `README.md` にインストール方法・使い方・追っかけ再生およびタイムシフト管理の手順を整備しました（#47）。

## [0.2.0] - 2026-12-02

- **Modern UI と操作性**: モダン GUI モード、`PerMonitorV2` 高 DPI スケーリング、一覧／詳細スプリッター復元、チャンネル一覧のソート順永続化、日本語設定ダイアログ、リレーツリー色分け表示を追加しました。
- **再生機能・通知音**: 内蔵 `libmpv` プレイヤー（自動セットアップ・再生中音声出力切替・低遅延・マウスジェスチャー・BBS スレッド表示）および外部プレイヤー（`PCRPlayer64.exe` / `DSPlayer` / カスタム引数）連携を実装しました。また、通知音に任意の音声ファイル（MP3/M4A/FLAC/OGG/WAV 等）を設定・参照できるよう対応し、Windows Media Foundation による再生をサポートしました。
- **録画機能**: FLV タイムスタンプ正規化およびデコード可能開始点検出に対応した手動・ルールベース自動録画、録画履歴／ライブラリ／ルール編集 UI を統合しました。あわせてスマートリレー有効時の録画アタッチ失敗・復旧直後 `HEAD`／初回 `DATA` の不連続誤検知を修正し、手動録画の診断ログを追加しました。
- **配信・スマートリレー・ネットワーク**: OBS RTMP → FLV → PCP 配信ホスト、YP アナウンス（HTTPS YP / ポート省略 Tracker 対応）、NAT-PMP ポート自動開放、ポート開放確認機能、およびスマートリレー Phase 3（リレーツリー WAN 表示・上部バー反映・候補選定・メタデータ互換・帯域耐性・接続中上流ノードの鮮度維持）を実装・改善しました。
- **セキュリティ・配布・保守整備**: `SECURITY.md` の追加および外部 URL スキーム検証・リリースワークフロー（`release.yml`）・DLL 検索パス・ランタイム展開パス検証のセキュリティ強化、リポジトリルート直下の整理とバージョン表記（`0.2.0`）統一、Windows x64 Portable / Self-Contained / Inno Setup 配布および GitHub Releases 更新確認を整備しました。

### Smart Relay・OBS 配信・録画基盤の詳細履歴

- Smart Relay Phase W: opt-in fixed receiving port on the existing shared PCP
  listener, exact current Owner routing, shared loopback/public Admission and
  owner-local referrals. Public children now participate in Coordinator recovery
  and actual-cleanup accounting. Reused central NAT demand/renewal/compensation;
  Classic/Modern WAN opt-in defaults OFF and applies at next startup. Mapping and
  TCP state remain distinct from reachability. ADR-0495 / PCN-0505 record managed
  TCP integration and **WAN実機受入未確認**; no PCP wire or publishing/YP ID change.

- Smart Relay Phase C: opt-in EOF/Unavailable recovery with owner-scoped peer
  selection, eight-target/thirty-second waves, four shared negotiation slots,
  limited/persistent backoff, accepted-DATA cursors and explicit media-generation
  cleanup. Existing GUI Relay can opt in through NOVA_SMART_RELAY_RECOVERY;
  default behavior and PCP wire remain unchanged. ADR-0494 / PCN-0504 record
  managed checks and physical/WAN limits.

- Smart Relay Phase B: added owner-scoped bounded HOST candidates, safe global
  IPv4 filtering and ordered OLEH/HOST/QUIT 1003 capacity referrals on the existing
  PCP relay path. ADR-0493 / PCN-0503 record managed validation and limits;
  no automatic recovery, ID migration, BCST routing or WAN readiness is claimed.

- Smart Relay Phase 0 / A-1: documented current ID/Owner contracts, corrected
  capacity refusal to OLEH/QUIT 1003, preserved legacy 503/OLEH/QUIT 0 handling,
  and retained typed QUIT reasons without masking explicit protocol/auth errors.
  ADR-0492 / PCN-0502 record the managed scope; no SID migration, recovery or WAN
  readiness is claimed.

- Added headless local publish channel ownership over existing OBS ingest, relay fanout/PCP TCP server, HTTP-FLV source and recording registration tokens. Added bounded drain/cancellation cleanup and managed early/late localhost RTMP-to-relay/HTTP-to-parser roundtrips. HTTP bootstrap now emits AVC before AAC for the existing managed parser. Real OBS interoperability and physical A/V remain unverified.

- Added the one-generation IPv4 loopback OBS RTMP/AMF0 ingest foundation for classic AVC and AAC-LC, with bounded FLV bootstrap, initial IDR admission, awaited PCP HEAD/DATA delivery and terminal cleanup. ADR-0491 / PCN-0501 document the managed library boundary; application broadcast hosting and actual OBS/physical acceptance remain subsequent work.

- Added the PR #242 headless manual/automatic recording runtime over existing PCP relay fan-out, with per-channel shared session ownership, source-start cancellation on stop, `.partial` file finalization, and a managed PCP-to-file integration test. Its design and managed-review snapshot are documented in ADR-0490 and PCN-0500. Subsequent closeout established **END-USER RECORDING ACCEPTANCE — PROVEN** and **FLV TIMESTAMP NORMALIZATION — PHYSICAL ACCEPTANCE PROVEN**; run IDs and predecessor code-head provenance are recorded in [PR #242](https://github.com/Matsuda7144/PeerCast-Nova/pull/242).
- GUI recording controls and rule editing remain separate work in [PR #230](https://github.com/Matsuda7144/PeerCast-Nova/pull/230). Recording-start keyframe quality remains deferred.

Detailed history through 0.0.8g remains preserved in Git history at commit
`f078dab5372a45a8c577c1c802a697ab72b45c02` and in milestone ADR/PCN records.

### Documentation maintenance

- Added repository contract tests for ADR/PCN filename and heading consistency, latest-pair synchronization across current documents, Navigation Markdown links, and ROADMAP document paths.
- Added contributor and pull-request checklist guidance for synchronized ADR/PCN documentation updates.
- Shifted the post-ADR-0473 primary direction from continued metadata-only expansion to a regular MP4 H.264／AAC production vertical slice for the 0.1.0 Genesis candidate, while preserving the fragmented-MP4 managed foundation as later work.
- Documented the narrower ADR granularity policy for architecture, ownership, lifecycle, compatibility, safety, authorization, and production decisions.

### Post-0.0.10e - Bounded ISO BMFF AVC, AAC, and packet-to-event metadata

- Added ADR-0232 bounded ISO BMFF AVC sample framing over the already owned edited-sample payload.
- Reconciled the selected `avcC` NAL length width and sample-description index, bounded NAL-unit count, and rejected empty, zero-length, truncated, or partial framing.
- Projected non-owning NAL-unit ranges without Annex-B conversion, parameter-set injection, decoder submission, native execution, or physical output.
- Added the corresponding focused managed tests and PCN-0242 review.
- Added ADR-0233 bounded `esds` outer ES descriptor parsing with exact FullBox, optional-field, direct-child, ownership, and descriptor-count boundaries.
- Required unique ordered decoder-config and SL-config children without inferring decoder-config, AAC AudioSpecificConfig, or SL-config body semantics; added PCN-0243 and focused managed tests.
- Added ADR-0234 audio DecoderConfigDescriptor fixed-body and bounded nested-descriptor parsing with one owned nonempty DecoderSpecificInfo payload; added PCN-0244 and focused managed tests.
- Added ADR-0235 bit-precise leading AudioSpecificConfig projection for normal and extended object types, indexed and explicit sampling rates, and channel configuration; added PCN-0245 and focused managed tests.
- Added ADR-0236 conditional GASpecificConfig projection for supported General Audio object types, including core-coder, scalable, ER BSAC, and resilience fields; added PCN-0246 and focused managed tests.
- Added ADR-0237 exact predefined-MP4 SLConfigDescriptor projection with owned-hierarchy and strict payload boundaries; added PCN-0247 and focused managed tests.
- Added ADR-0238 explicit SBR/PS extension parsing for leading Audio Object Type `5`／`29`, including bounded extension frequency, core type, and ER BSAC channel fields; added PCN-0248 and focused managed tests.
- Added ADR-0239 explicit-extension-to-GASpecificConfig composition with exact bit-position and source provenance; added PCN-0249 and focused managed tests.
- Added ADR-0240 immediate implicit-SBR sync-extension parsing for supported direct non-ER General Audio configurations with optional bounded extension frequency; added PCN-0250 and focused managed tests.
- Added ADR-0241 optional secondary implicit-PS marker and presence-bit projection; added PCN-0251 and focused managed tests.
- Added ADR-0242 non-copying AVC NAL-header classification with VCL, IDR, parameter-set, and aggregate presence projection; added PCN-0252 and focused managed tests.
- Added ADR-0243 bounded non-materialized `avcC` parameter-set prefix planning with kind, length-prefix, count, and packet-byte validation; added PCN-0253 and focused managed tests.
- Added ADR-0244 exact owned one-to-four-byte big-endian AVC length-prefixed materialization from the bounded prefix plan; added PCN-0254 and focused managed tests.
- Added ADR-0245 exact owned four-byte-start-code AVC Annex-B materialization from the same bounded plan; added PCN-0255 and focused managed tests.
- Added ADR-0246 exact owned sample-only Annex-B conversion without configuration parameter sets; added PCN-0256 and focused managed tests.
- Added ADR-0247 explicit source-bound selection across original／prefixed length and sample-only／prefixed Annex-B payload forms; added PCN-0257 and focused managed tests.
- Added ADR-0248 exact mapping of caller-stated Annex-B and in-band parameter-set requirements to one explicit AVC payload format; added PCN-0258 and focused managed tests.
- Added ADR-0249 bounded end-to-end managed AVC payload composition that constructs only artifacts required by the resolved format; added PCN-0259 and focused managed tests.
- Added ADR-0250 exact direct／explicit-core GA Specific Config prefix projection through the optional Program Config Element start; added PCN-0260 and focused managed tests.
- Added ADR-0251 bounded Program Config Element fixed-header and element-count projection without parsing its variable body; added PCN-0261 and focused managed tests.
- Added ADR-0252 bounded Program Config Element mixdown, element-list, alignment, and owned-comment parsing; added PCN-0262 and focused managed tests.
- Added ADR-0253 bounded PCE channel-count topology and duplicate element-identity rejection without inferring speaker positions; added PCN-0263 and focused managed tests.
- Added ADR-0254 exact PCE-aware GA Specific Config continuation with source-bound conditional field projection; added PCN-0264 and focused managed tests.
- Added ADR-0255 bounded ER Audio `epConfig` projection, distinguishing non-ER input, truncation, and unsupported Error Protection Specific Config; added PCN-0265 and focused managed tests.
- Added ADR-0256 ER post-config entry into the bounded implicit SBR／PS sync-extension path; added PCN-0266 and focused managed tests.
- Added ADR-0257 source-bound AAC declared sampling-frequency and core channel-count facts for indexed and PCE configurations; added PCN-0267 and focused managed tests.
- Added ADR-0258 conflict-free explicit／implicit AAC SBR／PS signalling facts and effective signalled sampling-frequency resolution; added PCN-0268 and focused managed tests.
- Added ADR-0259 managed AAC decoder-format intent with mono-only PS-to-stereo projection and no native decoder interaction; added PCN-0269 and focused managed tests.
- Added ADR-0260 exact size-bounded owned AAC AudioSpecificConfig extradata tied to decoder-format intent; added PCN-0270 and focused managed tests.
- Added ADR-0261 validated managed adaptation from owned ISO BMFF AAC facts to the existing FFmpeg codec-parameter input boundary; added PCN-0271 and focused managed tests.
- Added ADR-0262 source-bound managed AAC codec-parameter creation with exact 64-byte zero padding and disposable lease ownership; added PCN-0272 and focused managed tests.
- Added ADR-0263 managed-only AAC parameter-transfer planning with exact symbol requirements, retained source ownership, and no native invocation; added PCN-0273 and focused managed tests.
- Added ADR-0264 source-bound PCE channel-slot mapping across front, side, back, and LFE regions without inferring physical speaker positions; added PCN-0274 and focused managed tests.
- Added ADR-0265 bounded managed AAC transfer-symbol declaration coverage without runtime loading, ABI verification, address resolution, or native invocation; added PCN-0275 and focused managed tests.
- Added ADR-0266 bounded binding of AAC plan facts to caller-declared codec, sample-rate, and channel capabilities without treating them as verified runtime evidence; added PCN-0276 and focused managed tests.
- Added ADR-0267 exact ER Audio `epConfig` requirement facts for values zero through three without parsing or skipping Error Protection Specific Config; added PCN-0277 and focused managed tests.
- Added ADR-0268 fail-closed end-to-end AAC managed decoder preparation with single-owner success and deterministic partial-failure cleanup; added PCN-0278 and focused managed tests.
- Added ADR-0269 source-bound `mp4a` versus effective AAC sample-rate and channel-count consistency facts without choosing mismatch admission policy; added PCN-0279 and focused managed tests.
- Added ADR-0270 explicit AAC sample-entry consistency policy with strict agreement or caller-approved effective-facts admission and no implicit override; added PCN-0280 and focused managed tests.
- Added ADR-0271 sample-entry-aware managed AAC decoder preparation with policy-first admission, retained source identity, and single-owner cleanup; added PCN-0281 and focused managed tests.
- Added ADR-0272 explicit PCE speaker-position assignment with exact slot coverage, uniqueness, LFE agreement, and no inferred layout; added PCN-0282 and focused managed tests.
- Added ADR-0273 bounded ER Error Protection Specific Config fixed-prefix parsing with exact fields and a limited predefined-set count; added PCN-0283 and focused managed tests.
- Added ADR-0274 bounded ER Error Protection first-set header parsing that stops before class bodies and does not infer later set counts; added PCN-0284 and focused managed tests.
- Added ADR-0275 bounded ER Error Protection first-class parsing across conditional escape, concatenation, FEC, interleave, length, rate, and CRC fields; added PCN-0285 and focused managed tests.
- Added ADR-0276 bounded ER Error Protection first-set traversal with indexed classes and exact reordered-output permutation validation; added PCN-0286 and focused managed tests.
- Added ADR-0277 bounded ER Error Protection second-set header parsing from the exact first-set end without inferring a contiguous count vector; added PCN-0287 and focused managed tests.
- Added ADR-0278 bounded ER Error Protection second-set first-class parsing from the exact post-count position with second-set ownership; added PCN-0288 and focused managed tests.
- Added ADR-0279 bounded ER Error Protection second-set traversal with indexed classes and exact reordered-output permutation validation; added PCN-0289 and focused managed tests.
- Added ADR-0280 bounded ER Error Protection third-set header parsing from the exact second-set end; added PCN-0290 and focused managed tests.
- Added ADR-0281 bounded ER Error Protection third-set first-class parsing with retained third-set ownership; added PCN-0291 and focused managed tests.
- Added ADR-0282 bounded ER Error Protection third-set traversal with exact reordered-output permutation validation; added PCN-0292 and focused managed tests.
- Added ADR-0283 general bounded ER Error Protection predefined-set traversal with aggregate class limits and per-set permutation validation; added PCN-0293 and focused managed tests.
- Added ADR-0284 bounded ER Error Protection header-protection parsing with conditional 5-bit rate and CRC-length fields; added PCN-0294 and focused managed tests.
- Added ADR-0285 complete bounded Error Protection Specific Config ownership and ADR-0286 fact-only `directMapping` parsing; added PCN-0295/0296 and focused managed tests.
- Added ADR-0287 enabled-only direct-mapping admission and ADR-0288 source-bound ER configuration admission across `epConfig` zero through three; added PCN-0297/0298 and focused managed tests.
- Added ADR-0289 source-bound composition of admitted ER configuration with managed AAC decoder preparation; added PCN-0299 and focused managed tests.
- Added ADR-0290 bounded PCE speaker-assignment projection to a WaveFormat channel mask and explicit source-to-platform order; added PCN-0300 and focused managed tests.
- Added ADR-0291 bounded managed-only PCE channel-reorder planning with an exact source permutation; added PCN-0301 and focused managed tests.
- Added ADR-0292 exact PCE-topology binding between the reorder plan and managed AAC decoder preparation; added PCN-0302 and focused managed tests.
- Added ADR-0293 size-bounded managed PCE channel reordering for canonical interleaved PCM frames; added PCN-0303 and focused arbitrary-byte tests.
- Added ADR-0294 managed PCE explicit-channel-layout transfer requirements with exact mask population and source ownership; added PCN-0304 and focused managed tests.
- Added ADR-0295 bounded declared-symbol coverage for the exact PCE channel-layout initializer; added PCN-0305 and focused managed tests.
- Added ADR-0296 end-to-end managed PCE explicit-layout preparation with one required-symbol set and deterministic lease cleanup; added PCN-0306 and focused managed tests.
- Added ADR-0297 immediate implicit SBR/PS continuation from the exact admitted ER configuration end, including `epConfig` two and three; added PCN-0307 and focused managed tests.
- Added ADR-0298 source-bound composition from admitted ER configuration and immediate SBR/PS to effective AAC decoder-format intent; added PCN-0308 and focused managed tests.
- Added ADR-0299 final source-bound managed composition from admitted ER AAC format intent through owned decoder preparation and deterministic cleanup; added PCN-0309 and focused managed tests.

#### Managed ISO BMFF packet-to-event chain

- Added ADR-0300 codec-neutral managed packet projection for exact AVC-selected or AAC-original payload bytes with retained edited timing and sample-description identity; added PCN-0310 and focused managed tests.
- Added ADR-0301 exact track binding for codec packets with retained `tkhd`, `mdhd`, and `hdlr` sources plus fail-closed track ID, timescale, and media-kind validation; added PCN-0311 and focused managed tests.
- Added ADR-0302 exact movie-timing binding for track codec packets with unchanged rational edit appearances plus fail-closed media-timescale and known-duration validation; added PCN-0312 and focused managed tests.
- Added ADR-0303 bounded caller-ordered movie codec packet indexing with exact shared `mvhd` identity, unique track IDs, a 256-packet limit, and a read-only snapshot; added PCN-0313 and focused managed tests.
- Added ADR-0304 caller-explicit video and/or audio stream selection with exact indexed-source retention and fail-closed bounds, duplicate-role, and media-kind checks; added PCN-0314 and focused managed tests.
- Added ADR-0305 bounded selected-packet event projection with separate source-ordered video/audio appearance lists, exact rational movie timing, and a 65,536-appearance per-stream limit; added PCN-0315 and focused managed tests.
- Added ADR-0306 exact rational cross-stream packet-event ordering with deterministic ties and overflow-safe `BigInteger` comparison; added PCN-0316 and focused managed tests.
- Added ADR-0307 exact rational seconds metadata for ordered packet events with retained source identity and overflow-free `uint` denominator multiplication in `ulong`; added PCN-0317 and focused managed tests.
- Added ADR-0308 bounded immutable packet-event queue snapshots with deterministic sequence indexes and fail-closed order/time revalidation; added PCN-0318 and focused managed tests.
- Added ADR-0309 bounded immutable packet-event queue cursors with pure one-entry advance and explicit exhaustion; added PCN-0319 and focused managed tests.
- Added ADR-0310 exact immutable acknowledgement metadata for a source cursor, its exact queue entry, and one-step successor without claiming delivery; added PCN-0320 and focused managed tests.
- Added ADR-0311 caller-rate exact rational queue clock-time metadata with overflow-safe `BigInteger` numerators and no rounding or deadline semantics; added PCN-0321 and focused managed tests.
- Added ADR-0312 caller-explicit integral clock-time projection with independent `Floor`, `Ceiling`, or `RequireExact` start/end modes and empty-interval rejection; added PCN-0322 and focused managed tests.
- Added ADR-0313 caller-explicit signed `BigInteger` clock-origin projection with exact source identity and duration preservation and no clock acquisition; added PCN-0323 and focused managed tests.
- Added ADR-0314 bounded immutable ready/exclusive-expiration deadline metadata with exact source identity and no clock observation; added PCN-0324 and focused managed tests.
- Added ADR-0315 caller-explicit signed-tick deadline observation with exact `Pending`, `Ready`, and `Expired` boundaries and no clock acquisition; added PCN-0325 and focused managed tests.
- Added ADR-0316 caller-explicit ready-only or ready-plus-expired dispatch eligibility metadata without candidate selection or dispatch; added PCN-0326 and focused managed tests.
- Added ADR-0317 caller-bounded source-ordered dispatch candidate snapshots with eligible counts and truncation metadata but no side effects; added PCN-0327 and focused managed tests.
- Added ADR-0318 explicit immutable video/audio opaque `Guid` dispatch target identity sets without invocable resources; added PCN-0328 and focused managed tests.
- Added ADR-0319 exact candidate-to-media-target identity binding with fail-closed source and media-kind validation but no target resolution; added PCN-0329 and focused managed tests.
- Added ADR-0320 bounded immutable dispatch request metadata retaining exact target binding, media kind, codec packet payload, and deadline without invocation; added PCN-0330 and focused managed tests.
- Added ADR-0321 explicit bounded target capability declarations for opaque ID, video/audio media kind, and maximum payload size without invocable resources; added PCN-0331 and focused managed tests.
- Added ADR-0322 bounded exact request-to-capability resolution by target ID, media kind, and payload limit without runtime target lookup; added PCN-0332 and focused managed tests.
- Added ADR-0323 explicit bounded opaque runtime-target registrations with instance IDs, media kind, and nonzero generation but no instance references; added PCN-0333 and focused managed tests.
- Added ADR-0324 bounded exact resolution-to-runtime-registration lookup with source, media, and generation validation but no runtime access; added PCN-0334 and focused managed tests.
- Added ADR-0325 bounded immutable invocation-intent projection with a caller-explicit batch ID, exact source indexes, and opaque runtime identity without runtime access or invocation; added PCN-0335 and focused managed tests.
- Added ADR-0326 caller-explicit admitted/denied classification for exact source-ordered invocation intents without granting runtime access or invocation; added PCN-0336 and focused managed tests.
- Added ADR-0327 caller-bounded source-ordered admitted-invocation selection with total count and truncation metadata but no runtime access or invocation; added PCN-0337 and focused managed tests.
- Added ADR-0328 caller-bounded one-bit-step implicit SBR sync-extension search after exact direct-GA or admitted-ER configuration with exact marker provenance and distinct exhaustion outcomes; added PCN-0338 and focused managed tests.
- Added ADR-0329 factory-validated caller-explicit selection between immediate-only implicit SBR parsing and caller-bounded search, retaining exact direct-GA or admitted-ER source and optional search provenance; added PCN-0339 and focused managed tests.
- Added ADR-0330 bounded immutable same-track codec-packet sequences with exact shared source identity, strictly increasing nonzero sample numbers, and deterministic indexes; added PCN-0340 and focused managed tests.
- Added ADR-0331 immutable same-track packet-sequence cursors with exact one-entry advance, remaining count, and explicit exhaustion without mutation or delivery claims; added PCN-0341 and focused managed tests.
- Added ADR-0332 exact one-step same-track sequence acknowledgement metadata retaining source cursor, entry, and successor without delivery or consumption claims; added PCN-0342 and focused managed tests.
- Added ADR-0333 bounded caller-ordered same-movie track-sequence sets with unique track IDs and deterministic stream indexes but no selection or merge policy; added PCN-0343 and focused managed tests.
- Added ADR-0334 caller-explicit video and/or audio sequence selection from one exact same-movie sequence set with fail-closed role validation and no default inference or merge; added PCN-0344 and focused managed tests.
- Added ADR-0335 immutable initial cursor sets for exactly the caller-selected video and/or audio sequence roles with atomic failure and no advance or merge; added PCN-0345 and focused managed tests.
- Added ADR-0336 non-destructive exact current-entry snapshots for selected sequence cursors with role and whole-set exhaustion but no head comparison or merge; added PCN-0346 and focused managed tests.
- Added ADR-0337 overflow-safe exact rational movie-interval comparison for selected sequence heads with single-role and exhausted classifications but no tie-break, winner selection, or merge; added PCN-0347 and focused managed tests.
- Added ADR-0338 caller-explicit equal-interval preference and exact advance-role/source selection without cursor mutation, acknowledgement, or merge; added PCN-0348 and focused managed tests.
- Added ADR-0339 pure one-entry advance of exactly the selected sequence cursor with exact transition provenance and an immutable successor cursor set preserving the other role; added PCN-0349 and focused managed tests.
- Added ADR-0340 one caller-indexed exact cross-track merge-step projection retaining stream, entry, leading appearance, transition, and successor-state provenance without repeated traversal; added PCN-0350 and focused managed tests.
- Added ADR-0341 bounded immutable caller merge-step sequences with contiguous indexes, one exact tie policy, and reference-exact cursor-state chains; added PCN-0351 and focused managed tests.
- Added ADR-0342 caller-bounded pure managed cross-track packet traversal with automatic step indexes and explicit exhausted versus truncated state; added PCN-0352 and focused managed tests.
- Added ADR-0343 exact truncated-traversal continuation segments with cumulative starting indexes, retained tie policy, and no prior-step re-emission; added PCN-0353 and focused managed tests.
- Added ADR-0344 packet-level merge completion certificates requiring exact exhausted role cursors and equality between root remaining packets and cumulative steps; added PCN-0354 and focused managed tests.
- Added ADR-0345 exact global completed-step views over initial and continuation merge segments with reference-exact cursor chains and original-step provenance; added PCN-0355 and focused managed tests.
- Added ADR-0346 caller-bounded expansion of every completed packet edit appearance into an immutable overflow-safe exact rational event order; added PCN-0356 and focused managed tests.
- Added ADR-0347 immutable one-event cursors over exact bounded completed-merge event projections with explicit remaining count and exhaustion; added PCN-0357 and focused managed tests.
- Added ADR-0348 reference-exact completed-merge event cursor transition acknowledgements without consumption or delivery claims; added PCN-0358 and focused managed tests.
- Added ADR-0349 caller-bounded completed-merge event traversal retaining exact acknowledgement chains and exhaustion versus truncation; added PCN-0359 and focused managed tests.
- Added ADR-0350 exact continuation from truncated completed-merge event traversal final cursors without prior acknowledgement re-emission; added PCN-0360 and focused managed tests.
- Added ADR-0351 completed-merge event traversal completion certificates requiring exact root remaining count and exhausted final cursor equality; added PCN-0361 and focused managed tests.
- Added ADR-0352 exact contiguous global acknowledgement views across initial and continuation event traversal segments; added PCN-0362 and focused managed tests.
- Added ADR-0353 exact rational seconds metadata for completed event traversal acknowledgements using one exact shared movie timescale; added PCN-0363 and focused managed tests.
- Added ADR-0354 caller-explicit exact rational clock-tick metadata with overflow-safe `BigInteger` numerators and no rounding or clock access; added PCN-0364 and focused managed tests.
- Added ADR-0355 through ADR-0358 caller-explicit integral rounding and signed origin, bounded completed-traversal deadlines, and pure caller-tick deadline observation; added PCN-0365 through PCN-0368 and focused managed tests.
- Added ADR-0359 caller-explicit completed-traversal late-event eligibility and ADR-0360 caller-bounded source-ordered eligible candidate selection; added PCN-0369, PCN-0370, and focused managed tests.
- Added ADR-0361 through ADR-0363 opaque completed-traversal media target identities, exact candidate binding, and bounded packet/payload/deadline request metadata; added PCN-0371 through PCN-0373 and focused managed tests.
- Added ADR-0364 and ADR-0365 bounded caller-declared completed-traversal target capabilities and exact source-ordered request resolution; added PCN-0374, PCN-0375, and focused managed tests.
- Added ADR-0366 and ADR-0367 bounded opaque completed-traversal runtime target registrations and exact identity-only lookup; added PCN-0376, PCN-0377, and focused managed tests.
- Added ADR-0368 caller-identified source-ordered completed-traversal invocation intent metadata without runtime access or invocation; added PCN-0378 and focused managed tests.
- Added ADR-0369 and ADR-0370 caller-explicit completed-traversal invocation admission and bounded admitted selection without runtime access or authorization; added PCN-0379, PCN-0380, and focused managed tests.
- Added ADR-0371 caller-bounded contiguous ISO BMFF track sample-number planning over exact reconciled counts; added PCN-0381 and focused managed tests.
- Added ADR-0372 and ADR-0373 exact bounded track sample edit-admission classification and caller-bounded admitted selection; added PCN-0382, PCN-0383, and focused managed tests.
- Added ADR-0374 exact source-ordered admitted-sample absolute byte-range projection through reconciled chunk and size metadata; added PCN-0384 and focused managed tests.
- Added ADR-0375 through ADR-0377 exact bounded admitted-sample `mdat` containment, independently owned payload projection, and timing-bound packet-candidate projection; added PCN-0385 through PCN-0387 and focused managed tests.
- Added ADR-0378 and ADR-0379 exact source-ordered sample-description selection and bounded audio/visual sample-entry parse projections; added PCN-0388, PCN-0389, and focused managed tests.
- Added ADR-0380 exact source-ordered bounded `avcC` / `esds` codec-configuration projection; added PCN-0390 and focused managed tests.
- Added ADR-0381 through ADR-0383 bounded source-ordered managed AVC/AAC codec-packet composition plus exact track and movie binding projections; added PCN-0391 through PCN-0393 and focused managed tests.
- Added ADR-0384 through ADR-0387 exact sequence, bounded multi-track set, caller-explicit selection, and initial immutable cursor-set projections over the managed movie-track packet chain; added PCN-0394 through PCN-0397 and focused managed tests.
- Added ADR-0388 through ADR-0390 caller-bounded projected merge traversal, exact continuation, and exact exhaustion/count completion certification; added PCN-0398 through PCN-0400 and focused managed tests.
- Added ADR-0391 through ADR-0393 exact projected completed-step reconstruction, bounded rational event ordering, and immutable initial event cursor; added PCN-0401 through PCN-0403 and focused managed tests.
- Added ADR-0394 through ADR-0396 caller-bounded projected completed-event traversal, exact continuation without replay, and exact completion certification; added PCN-0404 through PCN-0406 and focused managed tests.
- Added ADR-0397 exact projected completed-event global acknowledgement-view reconstruction; added PCN-0407 and focused managed tests.
- Added ADR-0398 through ADR-0400 exact projected traversal rational seconds, caller-rate rational ticks, and caller-explicit integral rounding; added PCN-0408 through PCN-0410 and focused managed tests.
- Added ADR-0401 and ADR-0402 caller-explicit projected traversal clock origin and bounded immutable deadlines; added PCN-0411, PCN-0412, and focused managed tests.
- Added ADR-0403 through ADR-0408 caller-tick deadline observation, explicit eligibility, bounded candidate selection, opaque target sets, exact target binding, and immutable request metadata; added PCN-0413 through PCN-0418 and focused managed tests.
- Added ADR-0409 through ADR-0412 caller-declared target capabilities, exact resolution, opaque runtime-target identity registries, and identity-only lookup; added PCN-0419 through PCN-0422 and focused managed tests.
- Added ADR-0413 through ADR-0415 caller-identified immutable invocation intent, caller-explicit admission, and caller-bounded admitted selection metadata without invocation; added PCN-0423 through PCN-0425 and focused managed tests.
- Added ADR-0416 strict bounded fragmented-MP4 `trex` track-default parsing; added PCN-0426 and focused managed tests without fragment traversal or physical execution.
- Added ADR-0417 strict bounded fragmented-MP4 `mfhd` sequence-header parsing without continuity inference; added PCN-0427 and focused managed tests.
- Added ADR-0418 through ADR-0420 strict bounded fragmented-MP4 `tfhd`, `tfdt`, and `trun` leaf-box parsing; added PCN-0428 through PCN-0430 and focused managed tests without fragment traversal, inherited-default resolution, or physical execution.
- Added ADR-0421 pure managed fragmented sample-default resolution across `trex`, `tfhd`, and `trun`; added PCN-0431 and focused tests without traversal, timeline or data-offset calculation, media-data access, or physical execution.
- Added ADR-0422 exact arbitrary-precision fragmented sample decode/presentation timing projection from `tfdt` and one resolved run; added PCN-0432 and focused tests without timescale conversion, traversal, media-data access, or physical execution.
- Added ADR-0423 through ADR-0425 explicit fragment run data-origin resolution, arbitrary-precision sample byte ranges, and checked timing/range metadata joining; added PCN-0433 through PCN-0435 and focused tests without file, `mdat`, payload, decoder, traversal, or physical execution.
- Added ADR-0426 caller-timescale-bound exact rational fragment sample timing; added PCN-0436 and focused tests without rounding, clock, ordering, `mdat`, payload, decoder, traversal, or physical execution.
- Added ADR-0427 exact same-fragment presentation/decode/index ordering; added PCN-0437 and focused tests without cross-stream merge, clock, scheduler, `mdat`, payload, decoder, traversal, or physical execution.
- Added ADR-0428 through ADR-0432 exact movie-sequence and same-track decode continuity classification, two-dimensional binding, bounded endpoint-chain validation, and declarative summary; added PCN-0438 through PCN-0442 and focused tests without discovery, traversal, reset, clock, scheduler, payload, runtime, or physical execution.
- Added ADR-0433 through ADR-0435 exact fragment sample batch binding, continuity-chain binding, and bounded cross-fragment presentation merge; added PCN-0443 through PCN-0445 and focused tests without discovery, traversal, cursor, delivery, clock, scheduler, payload, runtime, or physical execution.
- Added ADR-0436 through ADR-0438 immutable fragment presentation-merge cursors, exact one-sample steps, and preflight-bounded exhaustive traversal; added PCN-0446 through PCN-0448 and focused tests without acknowledgement, delivery, clock, scheduler, payload, runtime, or physical execution.
- Added ADR-0439 exact fragment presentation-merge traversal completion proof with source/sample/cursor/index/count revalidation; added PCN-0449 and focused tests without acknowledgement, delivery, clock, scheduler, payload, runtime, or physical execution.
- Added ADR-0440 and ADR-0441 bounded non-delivery acknowledgement metadata reconstructed from exact completed fragment traversal steps and bound back to the completion source; added PCN-0450 and PCN-0451 with focused tests and no clock, scheduler, payload, runtime, or physical execution.
- Added ADR-0442 and ADR-0443 exact arbitrary-precision rational decode/presentation/duration timing for fragment traversal acknowledgements and exact source binding; added PCN-0452 and PCN-0453 with focused tests and no rounding, clock, deadline, scheduler, delivery, payload, runtime, or physical execution.
- Added ADR-0444 and ADR-0445 caller-tick-rate integral decode/presentation interval projection with explicit floor, ceiling, or exact rounding, correct negative timestamp rounding, and exact source binding; added PCN-0454 and PCN-0455 with focused tests and no clock, origin, deadline, scheduler, delivery, payload, runtime, or physical execution.
- Added ADR-0446 and ADR-0447 caller-signed arbitrary-precision clock-origin addition across exact integral decode/presentation intervals and exact source binding; added PCN-0456 and PCN-0457 with focused tests and no clock acquisition, deadline, scheduler, delivery, payload, runtime, or physical execution.
- Added ADR-0448 and ADR-0449 immutable signed decode/presentation ready and exclusive-expiration deadline metadata with exact clock-origin source binding; added PCN-0458 and PCN-0459 with focused tests and no current-time observation, state classification, scheduler, delivery, payload, runtime, or physical execution.
- Added ADR-0450 and ADR-0451 independent decode/presentation pending-ready-expired classification at one caller-signed observation tick with exact deadline-source binding; added PCN-0460 and PCN-0461 with focused tests and no clock acquisition, repeated observation, scheduler, delivery, payload, runtime, or physical execution.
- Added ADR-0452 and ADR-0453 independently caller-policy decode/presentation ready-only or ready-or-expired eligibility facts with exact observation-source binding; added PCN-0462 and PCN-0463 with focused tests and no candidate selection, scheduler, dispatch, delivery, payload, runtime, or physical execution.
- Added ADR-0454 and ADR-0455 caller-bounded source-order eligible selection under explicit require-both or require-either decode/presentation combination policy, with total/truncation facts and exact source binding; added PCN-0464 and PCN-0465 with focused tests and no scheduling, dispatch, delivery, payload, runtime, or physical execution.
- Added ADR-0456 and ADR-0457 target-free selected-candidate request metadata with exact track/fragment/sample/deadline identity, strictly increasing source indexes, size-matched byte ranges, and exact source binding; added PCN-0466 and PCN-0467 with focused tests and no payload access, target binding, scheduler, dispatch, delivery, runtime, or physical execution.
- Added ADR-0458 and ADR-0459 caller-explicit nonempty opaque fragment consumer identity and exact source-ordered request binding with candidate and track validation; added PCN-0468 and PCN-0469 with focused tests and no runtime lookup, capability access, payload access, dispatch, delivery, or physical execution.
- Added ADR-0460 and ADR-0461 caller-explicit nonempty opaque fragment consumer-batch identity and bounded immutable source-ordered batch projection with exact request and consumer checks; added PCN-0470 and PCN-0471 with focused tests and no scheduling, runtime lookup, payload access, dispatch, delivery, or physical execution.
- Added ADR-0462 and ADR-0463 bounded immutable fragment submission-intent metadata plus caller-explicit descriptive include/exclude classification with exact source, count, and enum validation; added PCN-0472 and PCN-0473 with focused tests and no authorization, selection, payload access, runtime lookup, invocation, dispatch, delivery, or physical execution.
- Added ADR-0464 caller-bounded source-order selection of exact included fragment submission intents with total and truncation facts; added PCN-0474 with focused tests and no authorization, payload access, runtime lookup, invocation, dispatch, delivery, or physical execution.
- Added ADR-0465 exact immutable selected-intent manifest metadata with opaque consumer/batch, track/fragment/sample/deadline, strictly ordered source, and size-matched byte-range validation; added PCN-0475 with focused tests and no payload access, authorization, runtime lookup, invocation, dispatch, delivery, or physical execution.
- Added ADR-0466 exact full-chain source binding from selected-intent manifest through selection, classification, and intent to its original consumer batch; added PCN-0476 with focused tests and no payload access, authorization, runtime lookup, invocation, dispatch, delivery, or physical execution.
- Added ADR-0467 and ADR-0468 declarative exact manifest identity/byte/deadline summary facts and bounded contiguous fragment batch/sequence segments with exact order, entry references, and byte totals; added PCN-0477 and PCN-0478 with focused tests and no packet composition, payload access, authorization, runtime lookup, invocation, dispatch, delivery, or physical execution.
- Added ADR-0469 and ADR-0470 bounded immutable manifest-segment cursor metadata and exact one-segment advancement with source immutability and terminal rejection; added PCN-0479 and PCN-0480 with focused tests and no acknowledgement, completion claim, payload access, authorization, runtime lookup, invocation, dispatch, delivery, or physical execution.
- Added ADR-0471 and ADR-0472 caller-bounded exhaustive manifest-segment cursor traversal and exact metadata-only completion certification with resumed/terminal support and full cursor-step identity validation; added PCN-0481 and PCN-0482 with focused tests and no acknowledgement, payload access, authorization, runtime lookup, invocation, dispatch, delivery, or physical execution.
- Added ADR-0473 exact non-acknowledging completed-segment reconstruction with completed/source indexes and exact cursor-step/segment references, including resumed traversal; added PCN-0483 with focused tests and no submission or delivery completion claim, payload access, authorization, runtime lookup, invocation, dispatch, delivery, or physical execution.
- Added ADR-0474 bounded regular-track demux composition that reuses the existing sample-plan-to-movie-packet chain in one finite operation, owns AVC／AAC compressed payloads, preserves exact source identity and sample-window truncation, and fails at the first rejected stage; added PCN-0484 and focused managed tests without runtime loading, native submission, scheduling, delivery, or physical execution.
- Added ADR-0475 bounded regular-movie demux composition that owns a same-movie caller-ordered track set, applies explicit AVC/AAC selection, and projects a bounded deterministic cross-track traversal with exact cursor state; added PCN-0485 and focused managed tests without runtime loading, native submission, scheduling, delivery, or physical execution.
- Added ADR-0476 selected regular-movie managed decoder preparation that owns the selected AVC configuration input and connects ordinary AAC-LC through exact format intent to the existing managed parameter lease and declared symbol/capability chain; added PCN-0486 and focused managed tests without runtime loading, decoder open, native submission, scheduling, delivery, or physical execution.
- Added ADR-0477 bounded AVC managed decoder preparation with owned padded H.264 codec parameters, exact transfer-plan requirements, caller-declared symbol coverage, bounded dimension/pixel capability binding, and aggregate cleanup; added PCN-0487 and focused managed tests without runtime lookup, library loading, native transfer, decoder open, scheduling, output, or physical execution.
- Added ADR-0478 exact selected AVC/AAC managed-preparation binding to caller-supplied verified ABI gate leases with role, codec, parameter, required-symbol-address, and disposed-state checks while borrowing gates and owning preparation cleanup; added PCN-0488 and focused inert managed tests without runtime discovery, loading, symbol lookup, native transfer, decoder open, output, or physical execution.
- Added ADR-0479 bounded regular-movie native decoder-session composition that consumes the exact verified binding, creates selected contexts in video-then-audio order, transfers managed parameters, configures exact `1 / mdhd.timescale` packet time bases, opens decoders, and cleans up partial failure; added PCN-0489 and focused injected-operation tests without runtime discovery, native invocation, packet submission, output, or physical execution.
- Added ADR-0480 bounded regular-movie metadata-aware native packet submission with exact precomputed merge order, owned payload, media-unit PTS/DTS/duration, stream index, track time base, IDR-derived key flag, retained same-packet backpressure, acceptance-only cursor advance, and terminal cleanup; added PCN-0490 and focused injected-operation tests without runtime discovery, native invocation, receive, output, or physical execution.
- Added ADR-0481 bounded regular-movie native decode progress with one-action packet/flush/receive advancement, managed-frame backpressure relief, exclusive frame completion ownership, bounded sequences, exhausted-only video-then-audio flush, per-role EOS drain, and aggregate cleanup; added PCN-0491 and focused injected-operation tests without runtime discovery, native invocation, output, or physical execution.
- Added ADR-0482 exact regular-movie scheduler ingress that validates and detaches the active managed-frame completion once, preserves cancellation-before-detach retry, advances frame and scheduler sequences only after accepted enqueue, and fails closed with scheduler-then-progress cleanup; added PCN-0492 and focused injected-operation tests without scheduler execution, runtime loading, native invocation, output, or physical execution.
- Added ADR-0483 exact regular-movie scheduler canonical sink delivery with one active reservation, exact selected decoder-context choice, success-only consumption, cancellation retention, alternating post-delivery preference, and fail-closed aggregate cleanup; added PCN-0493 and focused injected-operation tests without clock admission, output-device processing, runtime loading, native invocation, or physical execution.
- Added ADR-0484 exact regular-movie Windows output sink adaptation that projects canonical BGRA32 and interleaved PCM into generation-tagged existing output buffers without copying, commits only `Processed`, propagates cancellation, borrows output ownership, and fails closed on rejection; added PCN-0494 and focused inert-lifecycle tests without system D3D11, WASAPI, native invocation, device access, or physical execution.
- Added ADR-0485 caller-timed regular-movie scheduler delivery admission with exact reservation metadata and role generations, process-now-only sink access, retained wait and late-audio recovery, scheduler-consumed late-video drop, reset-required classification, and fail-closed timing rejection; added PCN-0495 and focused injected-decision tests without delay, system clock, output-device access, native invocation, or physical execution.
- Added ADR-0486 bounded regular-movie timed-delivery wait driving with decision-count, single-delay, and cumulative-wait limits, exact reservation retry, cancellation-preserving retention, active-drive exclusion, and fail-closed aggregate cleanup; added PCN-0496 and focused injected-delay tests without system-clock access, output activation, native invocation, or physical execution.
- Added ADR-0487 caller-quiesced regular-movie Windows output reconfiguration across buffer, stream, and binding layers with exact role generations, retained configuration, complete rollback, and terminal rollback fault; added PCN-0497 and focused inert-fake tests without actual D3D11, WASAPI, native invocation, or physical execution.
- Added ADR-0488 coordinated regular-movie timed-delivery reset with one exclusive drive/reset gate, exact output/sink/timing/delivery generation commit, retained scheduler reservation, previous-generation rollback, and terminal partial-reset cleanup; added PCN-0498 and focused injected-reset tests without output activation, native invocation, diagnostics, or physical execution.
- Added ADR-0489 caller-quiesced regular-movie native decoder discontinuity reset with selected audio-before-video context flush, healthy ownership retention, pre-operation cancellation, and terminal rejected/partial native-state cleanup; added PCN-0499 and focused injected tests without runtime loading, native invocation, output access, diagnostics, or physical execution.

### Post-0.0.10e - Bounded ISO BMFF / MP4 Parser Foundation

- Added the bounded non-physical playback and application slices in ADR-0167 through ADR-0172: opt-in decoded-buffer duration cutoff, non-native `Nova.App --help` / `--about`, sample-derived audio duration accounting, audio-only and default 250 ms production duration scope, and the exact opened-decoder `avcodec_flush_buffers` boundary.
- Added the bounded ISO BMFF / MP4 parser foundation in ADR-0173 through ADR-0231, covering box headers and traversal, `ftyp`, FullBox, movie/track/media metadata, sample tables and reconciliation, chunk/sample/byte-range/`mdat` lookup, timing and edit mapping, edited-sample admission/payload/packet-candidate boundaries, `avc1`/`avc3`, `mp4a`, bounded owned `avcC`, and MPEG-4 descriptor variable-length headers.
- Established ISO BMFF / MP4 as the second supported container-parser family alongside the existing bounded FLV v1 parser.
- Added the corresponding reviews through PCN-0241 and synchronized README and ROADMAP in PR #221.
- Kept AVC packet framing, `esds` hierarchy semantics, production MP4 demux composition, nested-box and streaming policy, fragmented MP4, and general application playback incomplete.
- Audited ADR numbering and confirmed ADR-0158 was skipped by assignment error; recorded it as a permanent numbering-error gap, following ADR-0082 and ADR-0096, with no retroactive reuse.
- Changed documentation only; no source or test code was modified.

### 0.0.10d Phase 6 - Granular pre-cleanup checkpoint diagnostics

- Split the aggregate pre-cleanup terminal-record rejection into fixed delivery-trace, audio/native-trace, trace-cardinality, and trace-result-consistency categories.
- Kept the previous aggregate category readable for retained failure records while new projections emit the exact fixed category.
- Recorded the consumed one-run evidence from exact main `7fbeb8b0dabd9c6af5b2dc9d065d66fd05faf53d`: child exit `1`, `DeliveryRejected`, `PreCleanupCheckpointRejected`, final native stage `ActivationCleanupCompleted`, no completed or terminal record, and failure-record SHA-256 `C60F9E2901F710DABC80DD1C26D0E5ADCB7DCEF5C50A767F989DAF6798F604A8`.
- Recorded the separate operator observation `Audio audible: Yes` for a recognizable beep; physical completion and formal audio acceptance remain unestablished.
- Performed no additional readiness capture, physical output, probe, or diagnostic as part of this change.

### 0.0.10d Phase 6 - Bounded readiness failure reasons

- Allowed the readiness capture wrapper to republish an inner failure reason only when stderr has the exact three-line non-authorizing shape and the reason exactly matches one of the readiness script's 19 fixed gate failures.
- Captured the inner Windows PowerShell process directly through `System.Diagnostics.Process`, with concurrent private stdout/stderr reads and strict UTF-8 temp-file storage, so neither parent-shell error-record decoration nor `Start-Process` environment-key collisions can prevent validation of that exact shape.
- Kept unknown, unexpected, additional, missing, oversized, or otherwise noncanonical inner stderr behind the existing generic failure.
- Continued to suppress raw stderr, paths, command output, exceptions, and arbitrary child text.
- Added a contract test that derives every fixed inner gate reason and requires the wrapper allowlist to remain synchronized.
- Recorded the consumed one-time readiness capture from exact main `14af68e564edb4dda6b5d627f06537722bb08748`: exit `1`, generic inner-script failure, no retained record, zero physical runs, and no activation of the conditional physical authorization.
- Recorded the consumed one-time readiness capture from exact main `63e737d348e4e72185977d8e2e6245537f7e5196`: `Start-Process` failed before creating the inner readiness process, the wrapper returned its fixed unexpected-capture failure, no record was retained, zero physical runs occurred, and the conditional physical authorization did not activate.
- Performed no readiness capture, physical output, standalone preflight, probe, or diagnostic as part of this change.

### 0.0.10d Phase 6 - Fail-closed audio render format contract

- Required each audio buffer's sample format, sample rate, and channel count to exactly match the initialized WASAPI stream before any native buffer access.
- Retained the initialized audio configuration in the managed stream snapshot and cleared it on reset or rollback.
- Configured controlled retained-fixture runs for packed 32-bit float output, matching the managed conversion of the fixture's decoded planar-float AAC frames.
- Added focused tests proving that format, rate, and channel mismatches cannot reach native audio processing.
- Recorded the consumed one-run evidence from exact main `757b3ad2f429efe9add83201f2656bf284d236b9`: child exit `C0000005`, last stage `ReleaseBufferEntering`, no completed or terminal record, and operator observation `Audio audible: No` for silence.
- Performed no additional readiness capture, physical output, probe, or diagnostic as part of this change.

### 0.0.10d Phase 6 - Bounded production cleanup stage diagnostics

- Added fixed native-audio stage markers around decoder-generation, parser, and generation-factory cleanup inside the production composition stop boundary.
- Preserved the existing outer production, buffer, stream, binding, and activation cleanup markers and the exact sanitized failure-record schema.
- Routed the existing non-perturbing render-evidence reporter into production cleanup only; ordinary paths retain the null reporter.
- Added exact allowlist and production cleanup ordering tests without loading the external runtime or starting physical output.
- Recorded the consumed one-run evidence from exact main `95ed72c1e02ca73052f236c4ab93fd2ed94f037e`: child exit `C0000374`, last stage `ProductionCleanupEntering`, no completed or terminal record, and operator observation `Audio audible: No` for noise-only output.
- The new sub-stages are prospective diagnostics only and do not authorize or repeat that physical run.

### 0.0.10d Phase 6 - Bounded terminal record rejection diagnostics

- Added fixed, reviewed terminal-record rejection categories for projection, identity and bounds, runner and lifecycle state, terminal claims, pre-cleanup and post-stop checkpoints, trace counters, cleanup stability, and canonical size.
- Kept the render command stdout contract unchanged while emitting at most one exact managed rejection marker to private child stderr when terminal-record projection fails.
- Advanced the sanitized child failure record to version 5 with one `Terminal-Record-Rejection` field.
- Retained a terminal-record rejection only from exactly one canonical allowlisted marker; unknown, additional, malformed, and noncanonical stderr becomes `None`.
- Kept canonical version 4, version 3, and version 2 child failure records readable with an effective terminal-record rejection of `None`.
- Added focused codec, command, child-capture, preflight, canonical-shape, legacy-compatibility, and fail-closed parsing tests.
- Performed no physical output, readiness capture, diagnostic, probe, or authorization-entrypoint execution as part of this change.

### 0.0.10d Phase 6 - Bounded controlled run result diagnostics

- Advanced the sanitized child failure record to version 4 with one `Controlled-Run-Result` field.
- Retained a controlled run result only when private child stdout is exactly one canonical `Result: <reviewed enum>` line; unknown, additional, malformed, and noncanonical output becomes `None`.
- Preserved raw stdout and stderr privacy, exact byte counts, the bounded native cleanup stage, and all existing non-acceptance claims.
- Kept canonical version 3 and version 2 child failure records readable with an effective controlled run result of `None`.
- Added focused codec, child-capture, preflight, canonical-shape, legacy-compatibility, and fail-closed parsing tests.
- Performed no physical output, readiness capture, diagnostic, probe, or authorization-entrypoint execution as part of this change.

### 0.0.10d Phase 5 - Explicit decoder packet time-base propagation

- Added a fail-closed `av_opt_set_q` boundary that applies the exact bounded FLV stream time base to `AVCodecContext` option `pkt_timebase` after parameter transfer and before codec open.
- Added `av_opt_set_q` to the reviewed `avutil-60` ABI symbol gate without using private structure offsets.
- Retained the successfully configured packet time base in the decoder context lease and cleared it during normal or failure cleanup.
- Used the retained time base only when `AVFrame.time_base` is exactly unset (`0/positive`); a valid raw frame time base remains authoritative and malformed raw values remain rejected.
- Preserved raw PTS, best-effort timestamp, duration, generation, sequence, discontinuity, frame ownership, and existing scheduler admission semantics without timestamp synthesis or retry.
- Added focused cross-platform tests for the public option call, state and cleanup rules, strict per-stream open order, raw/effective metadata conversion, managed-copy propagation, and ABI symbol admission.
- Recorded the boundary in ADR-0144 and PCN-0152. This change does not claim a successful physical video or audio run, operator-visible video, operator-audible audio, or completion of 0.0.10d.

### 0.0.10a - Approved FFmpeg Candidate Manifest Refresh

- Replaced the active built-in identity with `btbn.ffmpeg.20260721.win64.lgpl-shared`, fixed to the 70,510,808-byte archive and SHA-256 `50764B52D38CB0BAF8AF938C0E4CA886D2C6753B520B2C319B532ED5C17E7CBF`.
- Retained the 2026-07-15 candidate identity and five DLL digests as superseded audit and rejection history.
- Fixed exact lengths and SHA-256 values for the five load-role DLLs and the complete ten-file reviewed `bin` inventory.
- Required GPL disabled, nonfree disabled, shared enabled, and static disabled for accepted manifests.
- Added `d2d1.dll`, `dwrite.dll`, `iphlpapi.dll`, and `usp10.dll` as Windows system dependency allow-list entries; none is bundled by Nova or the FFmpeg runtime.
- Retained complete `-buildconf`, `-L`, and 223-file expanded inventory evidence as text only.
- Added integrity, configuration, ABI／symbol, dependency, superseded-history, and binary-exclusion tests plus ADR-0137 and PCN-0145.
- Kept all FFmpeg archives, executables, and DLLs outside Git and build／publish artifacts.
- Performed no native DLL load, runtime ABI／symbol execution, decoder-context creation, packet submission, native decode, D3D11／WASAPI activation, or audible／visible output.
- Selected 0.0.10b Controlled Real External-Runtime Native Decode Validation.
- Completed 0.0.10b controlled native decode by accepting padded planar／packed audio line sizes in `PlaybackDecoderFfmpegFrameDataBoundary` while copying only logical sample bytes and preserving fail-closed bounds and complete cleanup.

### 0.0.9z - Controlled Retained-Fixture Production Activation Validation

- Added a controlled cross-platform integration harness around the real finite application lifecycle and real production PCP／FLV composition.
- Fed real bounded FLV bootstrap and interleaved packet bytes through the real parser-created source session and source-bound generation.
- Derived exact 320×240 video and 48 kHz stereo audio configuration from the real production snapshot and admitted output at decoder generation 0.
- Injected one audio packet `EAGAIN`, then proved exactly one receive, one managed-frame completion, one scheduler transfer, and one retained packet retry.
- Preserved one retained frame through caller-visible `RetainedWouldBlock` without a hidden delivery retry.
- Committed a later caller-driven `AudioDelivered` result and released the retained scheduler ownership exactly once.
- Validated real discontinuity replacement: generation 0 stopped completely before generation／discontinuity 1 creation.
- Reconfigured lifecycle output-ready generation from 0 to 1 and returned to `Ready` only after exact snapshot agreement.
- Preserved production-first normal stop and kept the borrowed application dispatcher and window token outside cleanup ownership.
- Kept physical Windows activation, actual ABI／runtime loading, native FFmpeg receive, application window creation, and audible／visible playback injected and unclaimed.
- Added two focused cross-platform integration tests plus ADR-0136 and PCN-0144.
- Advanced README, ROADMAP, NAVIGATION, and CHANGELOG through 0.0.9z.
- Passed routine CircleCI restore, Release build with analyzers, full solution tests, and format verification on the controlled integration head.
- Selected 0.0.10a Controlled Real External-Runtime Decode Activation Review.


### 0.0.9y - Finite Approved External Runtime and Windows Lifecycle Activation Boundary

- Added `IPlaybackWindowsOutputDispatcher` as the explicit application-owned owner-thread invocation contract without a playback-owned thread, queue, message pump, timer, or resident loop.
- Added `PlaybackApprovedExternalRuntimeWindowsLifecycleBoundary` as one finite owner above probe, activation, binding, stream, buffer, and external-runtime production composition.
- Validated exact built-in approval or explicit host-attested policy, fixed-drive runtime-directory syntax, positive window token, canonical formats, and bounded configuration before probe, dispatcher, runtime-path, or native access.
- Routed activation, binding, initialization, processing, reset, resize, and teardown through the borrowed output dispatcher.
- Preserved the 0.0.9q generation-matched scheduler as the sole production scheduler-output authority and changed only the output execution seam.
- Blocked delivery until an exact parser stream description exists and binding, stream, and buffer snapshots match the active decoder generation.
- Added fixed initial video-bind／audio-bind／video-initialize／audio-initialize ordering.
- Added fixed replacement ordering: audio buffer reset, video buffer reset, audio stream reset, video stream reset, binding reset, video bind, audio bind, video initialize, audio initialize.
- Preserved scheduler ownership through wait, `WouldBlock`, initialization, binding, resize, audio recovery, clock-not-started, and reset-required results without hidden retry.
- Added explicit same-generation retained video resize with caller-driven later delivery.
- Made binding／stream／buffer device loss terminal for the complete lifecycle with production-first teardown and no in-place device recreation, reconnect, fallback, revival, or rollback.
- Added idempotent stop, active-operation cancellation, partial-construction cleanup, and preservation of the borrowed dispatcher and window token.
- Added copied lifecycle, generation, bounded stream-configuration, probe, activation, binding, stream, and buffer snapshots without exposing native or OS objects.
- Added ten cross-platform injected tests covering policy preflight, initial order, configuration admission, replacement order, retained resize, terminal device loss, idempotent stop, active cancellation, and activation-failure cleanup.
- Added ADR-0135 and PCN-0143 and advanced README, ROADMAP, and NAVIGATION.
- Documented narrow file-scoped CA1068, CA1859, and CA1861 rationale and restored routine CircleCI configuration after diagnostics.
- Passed routine CircleCI restore, Release build with analyzers, full solution tests, and format verification on the implementation and focused-test head.
- Selected 0.0.9z Controlled Retained-Fixture Production Activation Validation.
- Kept physical Windows output activation, application window／message loop, retained real-runtime fixture validation, real-media output, audible／visible playback, GUI, and FFmpeg binary distribution unavailable.

### 0.0.9x - Approved External Runtime and Windows Lifecycle Activation Review

- Reviewed the exact connection from the approved built-in FFmpeg production route and explicit host-attested unreviewed replacement route to the existing Windows 11 D3D11／WASAPI output boundaries.
- Confirmed that the application owns the window, message loop, and output dispatcher／owner thread.
- Kept MTA COM, D3D11 device/context, default WASAPI endpoint/client, event handle, binding, stream, and buffer ownership under one playback lifecycle owner.
- Identified that activation borrows are owner-thread-affine while production delivery resumes asynchronously, so direct concrete output calls do not prove production thread affinity.
- Selected one explicit application-provided dispatcher for every native activation, binding, initialization, processing, reset, and teardown operation.
- Prohibited a playback-owned dispatcher thread, command queue, message pump, timer, resident loop, or hidden retry.
- Kept the 0.0.9q generation-matched scheduler delivery as the sole production scheduler-output authority.
- Rejected insertion of the older 0.0.6y scheduler adapter into the production route.
- Required initial output binding and stream initialization only after an exact parser-created stream description exists.
- Required Windows binding, stream, and buffer generations to match the active decoder generation.
- Required discontinuity replacement to reconfigure output state to the new decoder generation without recreating D3D11 or WASAPI activation resources.
- Preserved scheduler ownership through `WouldBlock`, timing wait, initialization, binding, and resize requirements.
- Selected explicit same-generation video resize with caller-driven delivery retry.
- Selected terminal complete-lifecycle shutdown for device loss; no in-place device recreation, source reconnect, frame migration, generation revival, or fallback.
- Fixed normal and terminal cleanup order: stop production composition first, then dispose buffer, stream, binding, and activation on the owner dispatcher.
- Preserved the application-owned window and dispatcher through playback cleanup.
- Added ADR-0134 and PCN-0142 without changing runtime source or tests.
- Selected 0.0.9y Finite Approved External Runtime and Windows Lifecycle Activation Boundary.
- Kept physical Windows activation, controlled real-media output, audible／visible playback, GUI, and FFmpeg binary distribution unavailable.

### 0.0.9w - External LGPL Runtime Compliance and User Replacement Boundary

- Added `PlaybackFfmpegExternalRuntimeManifest` with immutable built-in and host-supplied origins and separate declaration, authorization, and review states.
- Kept only the exact built-in identity `ProjectReviewed`, `BuiltInApproved`, and `LicenseReview.Approved`; host manifests are `HostDeclared`, `HostAttested`, `Unreviewed`, and `LicenseReview.Pending`.
- Renamed the required license declaration constant to `RequiredDeclaredLicenseIdentifier` so a host declaration is not represented as Nova approval.
- Accepted only the declared string `LGPL-3.0-or-later` and exactly five reviewed FFmpeg shared-library roles.
- Required recognizable filenames, reviewed ABI majors, positive lengths, and SHA-256 digests for `avcodec`, `avformat`, `avutil`, `swresample`, and `swscale`.
- Rejected GPL, nonfree, LGPL-2.1, unknown, duplicate, missing, renamed, case-variant, path-bearing, wrong-ABI, invalid-length, and invalid-digest manifests.
- Kept runtime paths, URLs, commands, scripts, archives, download instructions, installation instructions, and fallback locations outside the manifest contract.
- Added `CreateHostSupplied` so a user or application host can attest one interface-compatible modified LGPL build without claiming Nova review.
- Added the dedicated `AllowHostAttestedRuntime` policy switch and rejected a host runtime before path observation or native work when it is absent.
- Preserved generic policy rejection of pending provenance and exact checksum verification for host replacements; later byte changes still produce a digest mismatch.
- Added `PlaybackFfmpegExternalRuntimeGenerationFactory` as a manifest-specific adapter over the existing production generation factory.
- Added `PlaybackFfmpegExternalRuntimeComposition` as the application-composition-root entry for the approved built-in or explicitly host-attested route.
- Reused the existing explicit-directory locator, retained directory and DLL handles, exact inventory verifier, PE dependency gate, ABI-major gate, and required-symbol gate.
- Kept generic backend registration, implicit discovery, network access, download, extraction, installation, update, fallback, resident pumping, second queues, and Windows resource ownership absent.
- Recorded exact BtbN release tag and commit, exact FFmpeg commit, candidate archive, and archive SHA-256 in `PROVENANCE.md`.
- Recorded that the original review did not retain verbatim `ffmpeg.exe -buildconf` and `ffmpeg.exe -L` transcripts and made those transcripts a hard gate for every future built-in approval.
- Added `THIRD-PARTY-LICENSES/FFmpeg` with prominent notice, runtime replacement instructions, readable GPLv3／LGPLv3 texts, deterministic GPLv3 gzip duplicate, fixed text hashes, provenance, and a distribution-terms guard.
- Required Nova-controlled EULA, installer, release, About, and translated terms to preserve reverse engineering for debugging LGPL-library modifications.
- Added FFmpeg trademark attribution and separated applicable license obligations from Nova's stricter no-bundling policy.
- Copied the complete FFmpeg legal directory into `Nova.Cli` build and publish output.
- Added focused manifest, host-attestation policy, replacement-integrity, legal-text, notice, provenance, release-guard, packaging, candidate-transition, and integration-probe tests.
- Updated obsolete pending-review probe expectations so the exact approved built-in candidate reaches the explicit runtime gate.
- Amended ADR-0133 and PCN-0141 and reconciled README, ROADMAP, NAVIGATION, legal policy, and provenance ledgers.
- Selected 0.0.9x Approved External Runtime and Windows Lifecycle Activation Review.
- Kept FFmpeg binary bundling／redistribution, Windows application lifecycle activation, controlled real-media decode／output validation, and audible／visible playback unavailable.

### 0.0.9v - FFmpeg Candidate License, Backend Registration, and Distribution Review

- Reviewed the exact pinned BtbN `win64-lgpl-shared` FFmpeg 8.1 candidate, archive identity, checksum, build variant, and license class.
- Confirmed that the reviewed class uses LGPLv3 shared libraries and is distinct from BtbN GPL and nonfree variants.
- Accepted external dynamic use as the permanent default architecture while keeping Nova source and binaries under Apache License 2.0.
- Prohibited FFmpeg executables, DLLs, headers, import libraries, and archives from Nova release, installer, update, and source artifacts.
- Prohibited mirroring, rehosting, automatic download, extraction, installation, update, fallback, `PATH`, registry, and implicit-directory discovery.
- Kept one explicit user／host-supplied runtime directory with exact filename, checksum, ABI-major, and required-symbol verification.
- Identified that a built-in fixed hash inventory cannot remain the only activated LGPL replacement route.
- Selected a host-owned manifest that lets users authorize an interface-compatible modified LGPL build without disabling integrity verification.
- Required activated distributions to include prominent FFmpeg notice material, verbatim GPLv3／LGPLv3 texts, and user-readable replacement instructions.
- Required Nova terms to preserve reverse engineering for debugging modifications to the LGPL library.
- Rejected production registration through generic `PlaybackDecoderBackendFactory`; selected explicit application-composition-root registration.
- Required production policy to allow third-party native code while keeping bundled code disabled.
- Recorded that a third party redistributing Nova with FFmpeg binaries is independently responsible for exact corresponding source, build configuration, patches, notices, and source availability.
- Required any future Nova-hosted runtime pack to pass a separate ADR and complete binary／source compliance archive.
- Recorded that BtbN daily asset retention is not part of Nova's runtime availability contract.
- Kept codec patent clearance outside this copyright-license architecture review.
- Added ADR-0132, PCN-0140, and `FFMPEG-EXTERNAL-RUNTIME-COMPLIANCE.md` without changing runtime source or tests.
- Kept the pinned candidate `LicenseReview.Pending` until license packaging, host-manifest validation, and replacement tests are implemented.
- Selected 0.0.9w External LGPL Runtime Compliance and User Replacement Boundary.

### 0.0.9u - Finite Production Generation Ingress and Replacement Composition Boundary

- Added `PlaybackProductionPcpFlvCompositionBoundary` as one serialized production owner from awaited PCP／FLV input through decode, scheduler transfer, caller-driven delivery, reset, and replacement.
- Kept `PlaybackPcpFlvAwaitedDecodeCompositionBoundary` unchanged for diagnostic and consumed-settlement comparison.
- Added an assembly-internal lifetime-checked forwarding bridge for exact decode snapshot, one-event submission, and one-frame receive through the singular 0.0.9s generation owner.
- Kept raw decode, native contexts, ABI gates, verified runtime leases, and Windows resources outside the public composition surface.
- Serialized packet input, explicit finalization, ordinary receive, flush drain, transfer, one-item delivery, reset, replacement, terminal cleanup, and stop through one operation gate.
- Validated decoded completion identity, generation, media, stream, sequence, frame role, and managed bytes before exactly one scheduler transfer attempt.
- Treated `Transferred` as final ownership settlement and prohibited all later completion access or disposal.
- Preserved scheduler reservations through wait, `WouldBlock`, initialization／binding／resize, audio recovery, clock-not-started, and reset-required delivery results.
- Made scheduler admission rejection terminal without capacity polling, frame reconstruction, hidden retry, or a second queue.
- Required old-generation `StopAsync` completion before parser discontinuity reset and replacement source／generation creation.
- Forbade overlapping generations, old-generation revival, rollback, and partial discontinuity-packet commit.
- Added ordered asynchronous terminal and stop cleanup while preserving the borrowed application-owned Windows output boundary.
- Added copied parser／generation／work／transfer／delivery／format snapshots without exposing native or OS resources.
- Added ten focused cross-platform tests plus ADR-0131 and PCN-0139.
- Isolated intentional CA1068, CA1822, and CA2250 contracts through SARIF status probes, added narrow file-scoped rationale, and restored routine CircleCI byte-for-byte.
- Selected 0.0.9v FFmpeg Candidate License, Backend Registration, and Distribution Review.
- Kept the pinned FFmpeg candidate `LicenseReview.Pending`, normal backend registration, FFmpeg distribution, Windows device activation, resident pumping, and audible／visible playback unavailable.

### 0.0.9t - Production Generation Ingress and Replacement Composition Review

- Reviewed the exact seam from awaited PCP／FLV parsing and source-bound decode into the complete 0.0.9s scheduler-delivery generation.
- Identified that the existing consumed-settlement composition cannot directly host production transfer because `Transferred` detaches the frame and consumes the completion.
- Prohibited post-transfer completion validation or disposal and kept the existing consumed-settlement boundary unchanged for diagnostics and comparison.
- Selected a new production-specific composition with internal lifetime-checked forwarding for decode snapshot, one-event submission, and one-frame receive through the singular generation owner.
- Required packet input, finalization, receive／drain, transfer, one-item delivery, reset, replacement, and stop to serialize through one composition operation gate.
- Kept decoded transfer one-shot and made rejected scheduler admission terminal without capacity polling, hidden retry, or a second queue.
- Kept delivery caller-driven outside the PCP callback and retained scheduler ownership through wait, output backpressure, initialization／binding／resize, audio recovery, clock, and reset requirements.
- Required asynchronous old-generation stop before parser discontinuity disposes the borrowed source session.
- Required replacement generation creation only after a new exact parser source description and forbade overlap, old-generation revival, rollback, or partial packet commit.
- Kept Windows activation／binding／stream and device recovery application-owned and required snapshots to copy only generation and parser-derived stream configuration.
- Defined one ordered asynchronous terminal cleanup path: close admission, cancel／await operation, stop generation, dispose parser／source, dispose dedicated factory, preserve borrowed output.
- Preserved the pinned FFmpeg candidate as `LicenseReview.Pending`, normal backend registration unchanged, and default production creation fail closed before runtime observation.
- Selected 0.0.9u Finite Production Generation Ingress and Replacement Composition Boundary.
- Added ADR-0130 and PCN-0138 without changing runtime source or tests.
- Kept backend activation, Windows device activation, FFmpeg distribution, continuous pumping, and audible／visible playback unavailable.

### 0.0.9s - Policy-gated Production Decoder Generation Factory Boundary

- Added `PlaybackProductionDecoderGenerationFactory` as one serialized finite construction boundary for the complete 0.0.9q generation.
- Evaluated candidate provenance and backend policy before FLV binding, runtime-path observation, ABI loading, or native work.
- Preserved the pinned FFmpeg candidate as `LicenseReview.Pending`, so public production creation returns `LicenseReviewPending` without observing the supplied path.
- Required Approved injected provenance plus explicit third-party and native-code policy permission before construction.
- Acquired independent video and audio verified-runtime leases and ABI gates and rejected shared identities.
- Constructed exact FLV binding, complete H.264／AAC native session, one-frame decode, fresh bounded scheduler, generation timing, and 0.0.9q delivery in fixed order.
- Returned only one complete caller-owned `PlaybackProductionDecoderGeneration` and exposed finite transfer, one-item delivery, reset, and stop operations.
- Kept source sessions and application-owned Windows output boundaries as non-owning borrows.
- Unwound only untransferred partial ownership in reverse order with reference-deduplicated cleanup.
- Serialized creation and made factory disposal cancel and await active construction without owning completed products.
- Added fixed policy, runtime, ABI, ownership, native-session, generation, cancellation, disposal, and fault results.
- Added ten focused cross-platform tests plus ADR-0129 and PCN-0137.
- Isolated one intentional CA1822 case and fixture-only call-log assertions through temporary status-encoding CircleCI jobs, then restored the routine configuration byte-for-byte.
- Selected 0.0.9t Production Generation Ingress and Replacement Composition Review.
- Kept candidate approval, normal backend registration, production PCP ingress composition, Windows activation, FFmpeg distribution, continuous pumping, and audible／visible playback unchanged.

### 0.0.9r - Production Decoder Generation Factory and Activation Review

- Reviewed production ownership from policy and verified runtime acquisition through independent video／audio ABI gate／context chains into the complete 0.0.9q generation.
- Required license／backend policy evaluation before runtime-path observation or native work.
- Preserved the pinned FFmpeg candidate as `LicenseReview.Pending`, so current production creation remains fail closed.
- Required two independently verified runtime leases and two distinct ABI gate leases because each context disposal consumes its own parent gate and runtime chain.
- Kept runtime acquisition explicit, host-installed, fixed-drive, and pinned-inventory-only without `PATH`, registry, network search, download, extraction, or bundling.
- Defined complete-product-only construction from exact FLV parameter binding through native session, decode boundary, fresh bounded scheduler, generation timing, and 0.0.9q delivery.
- Kept the FLV source session and Windows activation／binding／stream environment as non-owning application borrows.
- Defined reverse partial-failure cleanup and stop-old-before-create-new discontinuity replacement without overlap, revival, or rollback.
- Kept `PlaybackDecoderBackendFactory`, candidate provenance, normal backend registration, and distribution decisions unchanged.
- Selected 0.0.9s Policy-gated Production Decoder Generation Factory Boundary.
- Added ADR-0128 and PCN-0136 without changing runtime source or tests.
- Kept backend activation, Windows device activation, runtime distribution, continuous pumping, and audible／visible playback unavailable.

### 0.0.9q - Finite Generation-matched Scheduler Delivery and Output Lifecycle Boundary

- Added `PlaybackGenerationMatchedSchedulerDeliveryBoundary` as one finite owner of the exact source-bound decode generation, 0.0.9o scheduler ingress, and one-item delivery lifecycle.
- Required exact source, decoder／discontinuity generation, scheduler sequence, media role, frame liveness, and matching context role before output.
- Kept the source-bound native session as the sole video／audio context owner and selected only the matching H.264 or AAC context.
- Added one caller-driven reserve→reset／timing→adapt／convert→result-aware output→completion operation without a resident loop or hidden retry.
- Added typed scheduler reservation completion for retained, delivered, and dropped ownership while preserving the existing boolean API.
- Counted deliberate late-video removal as a scheduler drop rather than a delivery.
- Retained frames through `WouldBlock`, initialization／binding／resize requirements, audio recovery, cancellation, clock-not-started, and device loss.
- Added one-shot replacement-generation `DecoderReset` admission after successful timing／output reset and preserved the marker on cancellation or failure.
- Prevented decoded-completion detach while a scheduler delivery remained active.
- Added asynchronous stop that cancels and awaits active delivery before scheduler, decode-boundary, and native-session cleanup.
- Added ten focused cross-platform tests plus ADR-0127 and PCN-0135.
- Passed the initial routine CircleCI restore, Release build with analyzers, full test suite, and format verification without diagnostic configuration changes.
- Kept production generation factory, ABI-gate acquisition, backend activation, Windows device lifecycle, FFmpeg distribution, continuous pumping, and audible／visible playback unchanged.

### 0.0.9p - Generation-matched Scheduler Delivery and Output Lifecycle Review

- Reviewed the ownership connection from the 0.0.9o scheduler ingress through reservation, exact FFmpeg context selection, managed conversion, timing, and output lifecycle.
- Rejected production use of destructive `BoundedPlaybackScheduler.RunOneAsync` because it cannot retain a frame through output backpressure and accepts an unbound caller context.
- Selected scheduler reservation as the sole production delivery foundation and kept each operation finite and caller-driven.
- Required one generation owner with singular source-bound native-session ownership rather than a second decoder-context lifetime owner.
- Required video frames to use only their generation's video context and audio frames to use only the matching audio context.
- Selected an injected result-aware canonical output seam so `WouldBlock`, initialization／binding／resize, device loss, cancellation, and recovery can retain ownership.
- Required explicit delivered／dropped／retained reservation completion so deliberate video drop is not counted as delivery.
- Defined one-shot acknowledgement of the first replacement-generation `DecoderReset` after successful reset admission, avoiding an immutable-reservation reset loop.
- Required asynchronous shutdown: close admission, cancel and await active delivery, release active completion and scheduler ownership, then dispose native contexts.
- Kept Windows activation／binding／stream initialization and device-wide COM／OS resources externally owned.
- Selected 0.0.9q Finite Generation-matched Scheduler Delivery and Output Lifecycle Boundary.
- Added ADR-0126 and PCN-0134 without changing runtime source or tests.
- Kept production generation factory, backend activation, FFmpeg distribution, continuous pumping, and audible／visible playback unchanged.

### 0.0.9o - One-shot Decoded Completion Transfer and Scheduler Ingress Boundary

- Added explicit attached／detached／disposed ownership states to `PlaybackSourceBoundDecodedFrameCompletion`.
- Added generation-controlled one-shot detach authorized by the exact active `PlaybackSourceBoundOneFrameDecodeBoundary`.
- Revalidated source, decoder／discontinuity generation, media, stream, stream-local sequence, completion mode, managed bytes, frame liveness, and frame role before detach.
- Ensured completion disposal after detach releases decode backpressure without disposing the transferred managed frame.
- Added `PlaybackDecodedCompletionSchedulerIngressBoundary` as one generation-scoped owner of the existing bounded scheduler and matching decoder-context lifetime.
- Kept independent video／audio source sequences as identity and assigned a separate monotonic cross-media scheduler sequence.
- Committed source-admission sequence, scheduler sequence, accepted-transfer count, and first-frame `DecoderReset` only after accepted scheduler ownership.
- Preserved completion ownership, sequence state, and reset state on cancellation before detach.
- Made invalid completion, repeated transfer, sequence exhaustion, rejected／undefined enqueue, and enqueue exception terminal without rollback, frame reconstruction, or retry.
- Disposed scheduler frames before matching decoder-context lifetime on terminal cleanup and normal disposal.
- Added eleven focused cross-platform tests plus ADR-0125 and PCN-0133.
- Used temporary compiler／analyzer status-encoding CircleCI workflows to isolate CA1512 and nullable test diagnostics before restoring the routine merge gate.
- Kept direct awaited settlement, generation-matched scheduler delivery, production generation factory, backend activation, Windows output lifecycle, FFmpeg distribution, and audible／visible playback unchanged.

### 0.0.9m - Finite Awaited Decoded Completion Composition Boundary

- Added `PlaybackPcpFlvAwaitedDecodeCompositionBoundary` as a serialized finite composition from callback-scoped PCP payload through the real bounded FLV parser and the 0.0.9k source-bound decode generation.
- Kept the existing 0.0.9i boundary unchanged for compatibility and comparison while making the 0.0.9k boundary the new generation's sole packet-submission and native-receive authority.
- Advanced callback payload suffix only by exact parser `ConsumedByteCount` and completed each source-owned parser event before resuming the same PCP callback.
- Held retained packet／flush relief inside the open callback or explicit-finalization operation.
- Performed one native receive, one awaited exact-completion settlement, completion release, and one retry-only transition per relief cycle.
- Blocked parser suffix, later PCP input, and retained retry while decoded settlement remained incomplete.
- Bounded repeated `EAGAIN` by shared decode-operation, decoded-frame-count, and managed-byte budgets.
- Added one injected generation-scoped settlement seam and accepted only `Consumed` in this milestone; transferable scheduler ownership remains deferred.
- Revalidated exact source, decoder／discontinuity generation, media, stream, decoded sequence, managed bytes, frame liveness, and media role before and after settlement.
- Added callback-external one-frame ordinary receive and accepted-flush drain operations.
- Kept encoded finalization, independent video／audio flush acceptance, per-stream decoder EOF, and full decoder drain as distinct states.
- Replaced the old settlement and decode generation before parser discontinuity reset and new generation creation.
- Added eleven focused cross-platform tests for callback blocking, retry ordering, repeated relief, settlement rejection, cumulative budgets, ordinary receive, explicit finalization, independent drain, cancellation, discontinuity, and identity failure.
- Added ADR-0123 and PCN-0131 and documented a narrow CA2250 rationale for subordinate-enum／linked-stop cancellation translation after cleanup.
- Used temporary compiler/analyzer status-encoding workflows to isolate CS1026 and CA2250, then restored the routine CircleCI configuration byte-for-byte.
- Kept scheduler ownership transfer, production generation factory, backend activation, Windows output lifecycle, FFmpeg distribution, and audible／visible playback unchanged.

### 0.0.9l - Awaited Decoded Completion Composition Review

- Reviewed the ownership connection from the awaited PCP／FLV composition to the source-bound one-frame receive and EOS-drain boundary.
- Selected one future generation owner containing the 0.0.9k decode boundary rather than a parallel native session and submission state machine.
- Defined an injected awaited decoded-completion settlement seam where incomplete async work is the backpressure signal and completed outcomes are consumed, transferred, rejected, cancelled, or faulted.
- Required retained packet／flush relief to keep the PCP callback or explicit-finalization operation open until one decoded completion is settled and one retry-only transition completes.
- Kept ordinary post-accept receive and accepted-flush drain outside the packet callback as serialized one-frame caller operations.
- Separated encoded-input finalization, independent video／audio decoder EOF, and remaining downstream scheduler ownership.
- Reused `BoundedPlaybackScheduler` as the only decoded queue and rejected another composition-owned queue or resident pump.
- Identified that 0.0.9k stream-local video／audio sequences cannot directly satisfy the scheduler's single cross-media sequence; selected a separate checked generation-wide downstream-admission sequence committed only after accepted transfer.
- Required one-shot managed-frame detachment for scheduler ownership and generation-matched context lifetime for queued frames.
- Required explicit discontinuity to dispose active decoded ownership and old scheduler frames before the old decode boundary and native session.
- Defined shared relief frame／byte budgets, cancellation commit rules, terminal failure behavior, and decoded-completion／scheduler／decode-boundary／parser／factory cleanup order.
- Selected 0.0.9m Finite Awaited Decoded Completion Composition Boundary.
- Added ADR-0122 and PCN-0130 without changing runtime source or tests.

### 0.0.9k - Source-bound One-frame Receive and EOS Drain Boundary

- Added one exact source-bound decode generation that owns an opened native decoder session and one dedicated finite packet-submission state machine.
- Replaced state-only relief observation with a staged progress adapter so a successful native receive is copied exactly once before any retained retry.
- Performed at most one callback-scoped native receive and managed-frame copy per public receive operation.
- Added one source／generation／stream／media-bound decoded completion with independent checked video／audio sequence and managed-byte ownership.
- Allowed only one active decoded completion across the generation and committed sequence only after completion construction and work-budget acceptance.
- Added explicit ordinary, pending-submission relief, and accepted-flush drain modes.
- Retried retained packet／flush ownership only after the produced relief completion was released, with repeated `EAGAIN` requiring another frame and another finite retry operation.
- Drained accepted video and audio flushes independently one frame per call until each decoder EOF.
- Treated ordinary `NeedMoreInput` as normal and relief／flush-drain `NeedMoreInput` as terminal no progress.
- Added per-frame managed-byte limits, reusable frame-count／byte budgets, cancellation handling, fixed snapshots, and decoded-frame-first cleanup.
- Added eighteen focused cross-platform tests plus ADR-0121 and PCN-0129.
- Isolated CA1068 with a file-scoped documented analyzer setting and corrected the test fixture to use the required final `EndOfStream` source result for the second per-stream EOS.
- Restored the routine CircleCI configuration after diagnostics and kept PCP composition wiring, scheduler delivery, production activation, FFmpeg distribution, and audible／visible playback unchanged.

### 0.0.9j - Bounded Decode Iteration and Per-stream EOS Drain Review

- Reviewed decoded output after the 0.0.9i source-bound packet／flush composition.
- Confirmed that the current production `Advance` uses a state-only receive that frees a successful native frame before its data can be preserved.
- Selected one future source-bound receive authority that performs exactly one native receive and copies exactly one managed frame in the same callback-scoped operation.
- Required one active decoded completion across the generation with exact source, generation, stream, media, decoded sequence, and discontinuity identity.
- Required retained packet／flush retry only after a produced frame has been accepted; frame backpressure keeps both decoded and encoded ownership pending.
- Separated ordinary post-accept receive from the awaited PCP callback and limited each caller-driven operation to one frame.
- Distinguished parser EOS, accepted null-packet flush, flush-accepted drain, and decoder EOF.
- Required independent video／audio drain to EOF and rejected flush acceptance alone as full decoded completion.
- Defined mode-specific `NeedMoreInput`: normal after ordinary packet drain, no-progress failure during retained-send relief or accepted-flush drain.
- Defined frame-count／byte budgets, cancellation rules, discontinuity generation replacement, and decoded-frame-first cleanup.
- Selected 0.0.9k Source-bound One-frame Receive and EOS Drain Boundary.
- Added ADR-0120 and PCN-0128 without changing runtime source or tests.

### 0.0.9i - Finite Awaited PCP-to-FLV Composition Boundary

- Added a serialized awaited `IPcpChannelPacketConsumer` in `Nova.Playback`.
- Kept PCP packet payload memory callback-scoped and advanced a local suffix offset only by exact parser `ConsumedByteCount`.
- Supported multiple FLV records in one callback and one split record through the existing bounded parser carry without another encoded queue.
- Created one exact parser-source-bound decoder generation after `StreamDescriptionAvailable` through an injected factory.
- Passed every source-owned packet or per-stream EOS completion through the finite one-event submission state machine before resuming callback suffix input.
- Bounded parser operations and decoder advances independently and failed closed on no progress, accounting contradiction, identity／sequence／generation mismatch, rejected submission, undefined state, and work-limit exhaustion.
- Added separate explicit `CompleteInputAsync` for video-then-audio EOS and never inferred EOS from empty input, transport closure, reconnect, stop, timeout, cancellation, or failure.
- Replaced the submission state machine and native session before explicit parser discontinuity reset.
- Exposed fixed enum state, bounded counters, fixed-message terminal failure, and idempotent ordered cleanup.
- Added thirteen focused cross-platform tests plus ADR-0119 and PCN-0127.
- Kept production ABI-gate acquisition, backend activation, decoded-frame drain／ownership, scheduler ingress, output wiring, runtime distribution, and audible／visible playback unchanged.

### 0.0.9h - PCP Chunk-to-FLV Parser Composition Review

- Reviewed the awaited PCP packet callback through the 0.0.9g parser facade and the 0.0.9e submission state machine.
- Selected callback-held, zero-suffix-copy composition: keep `ConsumeAsync` incomplete until all payload bytes are consumed or copied into bounded parser carry.
- Required exact `ConsumedByteCount` offset accounting and completion-before-suffix processing.
- Required active parser／decoder completion and decoder `EAGAIN` to pause new parser and PCP input.
- Required bounded state-machine `Advance` transitions; no receive progress and operation-budget exhaustion fail closed.
- Required exact PCP channel／session／packet-sequence identity and exact parser-created source generation.
- Separated owner-invoked finalization because the packet-consumer interface has no EOS callback; transport close, reconnect, stop, timeout, cancellation, or failure are not EOS.
- Defined discontinuity generation replacement and ordered state-machine, native-session, parser, and generation cleanup.
- Selected 0.0.9i Finite Awaited PCP-to-FLV Composition Boundary.
- Added ADR-0118 and PCN-0126 without changing runtime source or tests.

### 0.0.9g - One-event Final EOS Sequencing

- Added a finite FLV parser facade for future production composition.
- Delegated ordinary parsing to the existing bounded FLV parser without changing packet payload, timing, or keyframe behavior.
- Latched final input only after all caller bytes were consumed and rejected incomplete final carry as truncated.
- Emitted video then audio EOS as separate source-owned completions through the exact parser-created source session.
- Preserved explicit per-stream EOS and emitted only the still-open stream during finalization.
- Tracked next per-stream sequence only from successfully constructed real parser completions.
- Preserved one-active-completion backpressure without a detached completion, copied EOS list, or second encoded queue.
- Accepted final signaling on an empty operation or alongside the last complete packet.
- Reset final, ended, and sequence state on explicit discontinuity.
- Composed both final EOS flushes through the 0.0.9e state machine.
- Added six focused tests plus ADR-0117 and PCN-0125.
- Kept PCP composition, native FFmpeg activation, decoded-frame ownership, output, backend activation, and runtime distribution unchanged.

### 0.0.9f - Controlled Retained FLV Fixture Validation

- Added one controlled in-memory FLV fixture using the real bounded FLV parser and exact parser-created source session.
- Passed real source-owned parser completions through the source-bound native-session identity and 0.0.9e state machine with injected native results.
- Preserved video／audio interleave, independent per-stream sequence, AVCC／AAC payload, DTS, signed composition-time PTS, and keyframe state.
- Verified packet and flush `EAGAIN` retention without a second encoded copy or hidden retry loop.
- Verified retained parser backpressure returns `ActiveCompletion` with zero consumed bytes.
- Verified each retained transition performs one receive and one retry only.
- Verified explicit video EOS followed by final audio EOS reaches independent flush acceptance.
- Recorded that an unpartitioned final completion containing both EOS events is rejected fail closed before native submission.
- Selected 0.0.9g One-event Final EOS Sequencing before PCP composition.
- Added two focused tests plus ADR-0116 and PCN-0124 without changing parser runtime behavior or production activation.

### 0.0.9e - Finite One-event Packet Submission State Machine

- Added one finite state machine over exactly one 0.0.9d packet or per-stream EOS completion.
- Split work into one initial `Begin` send／flush and one bounded `Advance` receive-plus-optional-retry transition.
- Performed at most one frame receive and at most one retained packet／flush retry per advance.
- Retried only after explicit frame progress and surfaced no-progress without a hidden loop.
- Retained the original native packet／flush completion and parser backpressure across repeated `EAGAIN`.
- Committed per-stream sequence and flush state only after native acceptance.
- Tracked independent video／audio flush acceptance and decoder EOF and rejected later input for ended streams.
- Rejected source mismatch, non-increasing sequence, concurrent input, invalid stream identity, and post-flush packets before native work.
- Added cancellation, terminal-failure, and idempotent packet-first cleanup without owning source or decoder sessions.
- Added fifteen focused tests plus ADR-0115 and PCN-0123.
- Kept resident decode, decoded-frame delivery, second encoded queues, PCP composition, backend activation, FFmpeg distribution, and playback unchanged.

### 0.0.9d - Metadata-aware Native Packet and Flush Boundary

- Added one finite source-bound operation for exactly one bounded FLV packet or per-stream EOS completion.
- Required exact source identity, stream ID, media kind, codec role, keyframe role, and snapshotted time base before native work.
- Mapped integral PTS, DTS, duration, stream index, time base, and keyframe state without implicit rescaling.
- Mapped unknown PTS/DTS to `AV_NOPTS_VALUE` and unknown duration to `0`; rejected negative duration and non-integral conversion.
- Allocated FFmpeg-owned packet and padded payload storage and wrote only the reviewed FFmpeg 8 x64 packet metadata prefix.
- Issued at most one packet send or null flush per operation.
- Retained native packet plus active parser completion on packet `EAGAIN`, and retained per-stream EOS completion on flush `EAGAIN`.
- Preserved source finite-read backpressure and packet-before-parser idempotent cleanup.
- Accepted first-stream EOS from `PacketsAvailable` and final-stream EOS from `EndOfStream` completions.
- Added fourteen focused tests plus ADR-0114 and PCN-0122.
- Kept receive iteration, hidden retry, second encoded queue, PCP composition, backend activation, FFmpeg distribution, and output unchanged.

### 0.0.9c - AVPacket Metadata and Flush ABI Review

- Approved one future metadata-aware native packet／flush boundary only for the exact verified FFmpeg 8 runtime identity.
- Rejected direct field writes under a major-version-only or arbitrary-runtime assumption.
- Required `av_packet_alloc`／`av_packet_free` ownership and prohibited managed allocation based on `sizeof(AVPacket)`.
- Approved only the reviewed PTS, DTS, data, size, stream index, key flag, duration, and time-base prefix needed for decoding.
- Mapped unknown timestamps to `AV_NOPTS_VALUE`, unknown duration to `0`, and parser keyframe state to `AV_PKT_FLAG_KEY`.
- Required exact source-session stream and time-base matching without implicit rescaling.
- Selected `avcodec_send_packet(context, NULL)` as the only EOS flush representation and kept `avcodec_flush_buffers` outside EOS drain.
- Required one finite send attempt, explicit `EAGAIN` retention, no second encoded queue, and no hidden retry or drain loop.
- Added ADR-0113 and PCN-0121. Runtime source, native ABI implementation, packet submission, flush execution, drain, PCP composition, activation, distribution, and output remain unchanged.
- Audited ADR／PCN numbering and recorded ADR-0096 and PCN-0104 as permanent numbering-error gaps, following the ADR-0082 precedent without retroactive reuse.

### 0.0.9b - Source-bound Opened Native Decoder Session

- Added one finite factory from a live FLV parameter binding plus distinct video/audio ABI gate leases into one opened H.264/AAC decoder session.
- Snapshotted exact source-session identity, stream IDs, and time bases before native work.
- Completed video context creation, parameter transfer, and codec open before beginning audio.
- Consumed the binding and both gates on every result and returned no partial configured or opened success state.
- Failed closed on invalid configuration, source disposal, context rejection, parameter-transfer rejection, codec-open rejection, and faults.
- Added audio-before-video idempotent cleanup without owning the parser or source demux session.
- Added six focused injected-operation tests and fixed one CS9124 test-only compiler issue.
- Added ADR-0112 and PCN-0120.
- Kept AVPacket metadata writes, packet submission, flush, drain, PCP composition, backend activation, and output unchanged.

### 0.0.9a - Timestamp-aware Packet Submission Architecture Review

- Determined that source-bound opened native contexts must exist before packet submission.
- Rejected the old diagnostic native decoder lease for real FLV composition because it lacks source identity, stream IDs, or time bases.
- Selected 0.0.9b for source-bound native session ownership and 0.0.9c for exact AVPacket metadata and flush ABI review.
- Required active parser-completion retention under decoder backpressure, explicit null-packet EOS flush, bounded drain, no second encoded queue, and no hidden retry loop.
- Added ADR-0111 and PCN-0119.

### 0.0.8z - FLV Session Decoder-Parameter Binding

- Added a pure managed adapter from one exact live FLV session to independently owned padded H.264/AAC codec-parameter leases.
- Preserved source identity, stream IDs, and `1/1000` time bases without native calls or packet consumption.
- Added ADR-0110 and PCN-0118.

### 0.0.8x-0.0.8y - Bounded FLV Parser and Composition Review

- Added the pure managed bounded FLV v1 parser with owned packet/EOS completions, strict AVC/AAC bootstrap, timestamps, discontinuity, and one-active-completion backpressure.
- Reviewed the parser-to-decoder seam and rejected metadata-losing reuse of the paired diagnostic packet transaction.
- Added ADR-0108/0109 and PCN-0116/0117.

### Earlier active playback milestones

0.0.8v and earlier active integration entries remain available in repository history and their ADR/PCN records.
