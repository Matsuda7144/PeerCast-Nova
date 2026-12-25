# セキュリティポリシー (Security Policy)

PeerCast Nova プロジェクトは、利用者の安全性および P2P ネットワークの健全性を重視しています。セキュリティ上の問題や脆弱性を発見された場合は、以下の手順に従ってご報告ください。

## サポート対象バージョン (Supported Versions)

現在セキュリティ修正の対象となるバージョンは次のとおりです。

| バージョン | サポート状況 |
| --- | --- |
| `0.8.x` | :white_check_mark: サポート対象（セキュリティ修正を提供） |
| `0.7.x` 以前 | :x: サポート終了 |

## 脆弱性の報告方法 (Reporting a Vulnerability)

**脆弱性の詳細や悪用手順（PoC）を、公開の GitHub Issue・Pull Request・掲示板等に直接投稿しないでください。**

脆弱性を発見された場合は、GitHub の **Private Vulnerability Reporting（Security Advisories）** より非公開でご報告ください。

- **報告窓口**: [GitHub Security Advisories（非公開報告）](https://github.com/Matsuda7144/PeerCast-Nova/security/advisories/new)

### 報告時に記載いただきたい情報

調査を迅速に進めるため、可能な範囲で以下の情報をお知らせください。

- 対象のバージョン（例: `v0.8.1`）および OS 環境（例: Windows 11 x64 / Ubuntu）
- 問題の種別と影響範囲（任意のコード実行、ローカルファイルアクセス、DoS など）
- 再現手順・再現条件（最小構成の再現方法や PoC）
- 関連ログやエラー内容（※ローカル IP アドレス、チャンネル ID、認証情報等の機微情報はマスクしてください）

### 対応方針

1. 報告受領後、内容を確認して原則 7 日以内を目安に初期応答を行います。
2. 影響範囲と再現性を確認し、修正方針の検討およびパッチ開発を進めます。
3. 修正版をリリースし、必要に応じて Security Advisory 上で情報を公開します。

## セキュリティ境界と設計方針 (Security Scope & Boundaries)

PeerCast Nova は以下の境界を前提に設計されています。

- **ネットワーク境界**:
  - PCP リレー、HTTP-FLV 再生エンドポイント（ループバック `127.0.0.1` 限定）、OBS RTMP / Enhanced RTMP v2 取り込み（ループバック限定、有界バッファおよび不正ヘッダ・過剰メタデータのフェイルクローズ検証）、UPnP IGD / NAT-PMP、および Yellow Pages（YP）取得を分離して管理しています。
  - UPnP IGD 探索・ポートマッピング（`UpnpIgdProtocol`）は選択されたデフォルトゲートウェイの IPv4 HTTP エンドポイント（ポート `1..65535`）のみを許可し、XML 応答サイズ上限（64 KiB）と DTD／外部エンティティ禁止により XXE および SSRF を防止しています。
  - HTTP-FLV 再生エンドポイント（`PcpHttpFlvPlaybackHost`）は `Origin` ヘッダを含むブラウザ由来のクロスオリジンリクエストおよび `Sec-Fetch-Site` が `same-origin` / `none` 以外のリクエストを拒否し、`Host` ヘッダが存在する場合は待受ポートに一致するループバックホスト（`127.0.0.1` / `localhost` / `[::1]`）のみを許可して DNS リバインディングを防止します。
  - YP 取得時はリダイレクト回数上限・応答サイズ上限・タイムアウトを制限し、過度なリソース消費を防止しています。さらに、公開ホストからの初回接続およびリダイレクト先での DNS 解決先を含め、HTTPS→HTTP ダウングレードおよびループバック／プライベート／リンクローカル IP へのアクセスを拒否します。
  - BBS 連携クライアント（`PlaybackBbsClient`）は応答サイズ上限（4 MiB）のストリーミング検証を行い、自動リダイレクトを無効化した上で許可 BBS ホスト間（HTTPS→HTTP ダウングレード不可・最大 5 回）のみ手動追従します。
  - OBS オーバーレイ HTTP / SSE サーバー（`PublishingOverlayHttpServer`）および追っかけ再生 HTTP ホスト（`RecordingTimeshiftHttpHost`）は `127.0.0.1` ループバック限定で待受し、`Origin` ヘッダ付きリクエスト・`Sec-Fetch-Site` クロスサイトリクエスト・許可されていない `Host` ヘッダを拒否し、ヘッダ読取タイムアウトを適用します。
  - OBS RTMP 取り込みのストリームキーは固定値ではなくプロファイル単位で暗号論的乱数（`publishing-stream-key.txt`）により生成・永続化され、照合時には UTF-8 の SHA-256 ダイジェストに対する定数時間比較（`CryptographicOperations.FixedTimeEquals`）を使用します。
- **設定バックアップ／インポートと外部ランタイム（`libmpv` / FFmpeg）および自動更新**:
  - 既定の配布パッケージには `libmpv` や FFmpeg のバイナリを同梱しません。
  - 内蔵 `libmpv` の公式自動導入機能では、HTTPS による取得・承認済み GitHub / CDN ホストへの手動リダイレクト検証・固定 SHA-256 ハッシュ検証・ZIP エントリのパストラバーサル検証を実施した上で配置しています。ユーザー設定 `mpv.conf` 読み込み時は、予約オプション（スクリプト実行・IPC・任意ファイル出力等）をリスト修飾サフィックス正規化込みで除外します。
  - アプリ内自動更新（`NovaReleaseUpdateChecker` / `NovaReleaseUpdater`）は、自動リダイレクトを無効化した上で承認済み GitHub / CDN ホストへの HTTPS リダイレクトのみ手動追従し、サイズ上限・ファイル名サニタイズ・`SHA256SUMS.txt` との定数時間 SHA-256 検証・起動直前の SHA-256 再検証を通過したパッケージのみ起動を許可します。
  - 設定バックアップ復元（`NovaBackupArchive`）、PeCaRecorder インポート（`PeCaRecorderImportSource`）、およびスナップショット保存先設定（`LibMpvScreenshotPaths`）では、混在スラッシュ（`\/` / `/\`）を含む UNC／デバイスパス・相対パス（録画保存先／通知音パス等）・代替データストリーム（ADS）・制御文字・不正な実行バイナリ拡張子を拒否します。また、外部プレイヤー実行ファイル・起動引数・`libmpv` パスが含まれる場合や、保存先フォルダー／ファイルが存在しない場合は復元確認ダイアログで明示的に警告します。
  - 内蔵プレイヤー（`libmpv`）の下部ステータスバー／ツールチップ（`LibMpvPlaybackStatusBarFormatter`）では、YP カタログや PCP メタデータ由来の文字列に含まれる制御文字・改行をサニタイズし、`TTS_NOPREFIX` / `DT_NOPREFIX` により意図しないアクセスキー解釈や表示崩れを防止しています。
- **外部 URL・外部プロセス起動**:
  - 外部プレイヤーの起動時は `UseShellExecute = false` を使用し、ループバックの HTTP-FLV 再生 URL のみを許可します。
  - 録画ファイルの外部再生・エクスプローラー表示・削除操作では、UNC／デバイスパス・混在スラッシュ・相対パス・制御文字・代替データストリームを拒否し、外部再生では許可された動画拡張子（`.flv` / `.mp4` / `.mkv` / `.ts` / `.wmv`）のローカルファイルのみを許可します。
  - ブラウザ起動時は `http://` および `https://` スキームのみを許可し、それ以外の URI スキームや制御文字を含む URL を拒否します。
- **Windows P/Invoke**:
  - Windows ネイティブ API の呼び出しには `[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` を指定し、作業ディレクトリ等からの意図しない DLL 読み込み（DLL ハイジャック）を防止しています。

## 対象外 (Out of Scope)

以下の外部要素に起因する問題は本リポジトリの直接の修正対象外です（必要に応じて各提供元へご報告ください）。

- サードパーティが運営する Yellow Pages サーバーや BBS サーバー側の挙動
- 外部プレイヤー（`PCRPlayer64.exe`、`DSPlayer` 等）自体の不具合・脆弱性
- 利用者が手動で配置した非公式の外部ランタイムバイナリに起因する問題
