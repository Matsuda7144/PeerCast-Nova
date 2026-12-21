# PeerCast Nova

> **Code for Community. Design for the Future.**

PeerCast Nova は、既存の PeerCast / PeerCastStation ネットワークとの互換性を保ちながら、P2P ライブ配信の視聴・リレー・録画・配信をシンプルに行えるオープンソースソフトウェアです。

- [最新版をダウンロード (GitHub Releases)](https://github.com/Matsuda7144/PeerCast-Nova/releases/latest)
- [変更履歴 (CHANGELOG.md)](CHANGELOG.md)
- [セキュリティポリシー (SECURITY.md)](SECURITY.md)
- [Apache License 2.0](LICENSE)

---

## 主な機能（v0.8.1）

- **チャンネル視聴とリレー**
  - Yellow Pages 一覧表示・検索・ソート順の永続化・お気に入り管理（グループ分類・グループ絞り込み・チャンネル別通知音カスタマイズ）・視聴履歴（自動記録・再視聴・個別／一括削除）・PeCaRecorder 準拠の NG／フィルタ管理（左ペイン「NG」「フィルタ」タブ・正規表現／色設定／通知抑止）・通知設定、PCP によるリレー配信。
- **内蔵プレイヤー（`libmpv`）と外部プレイヤー連携**
  - 内蔵 `libmpv` 再生（公式 `libmpv` 自動導入対応、PCRPlayer 風の下部ステータスバー詳細表示・詳細ツールチップ・配信経過時間／現在時刻クリック切替、枠なし／ミニプレイヤー時の右上ホバーボタン、チャンネル別音量記憶、リアルタイム音量自動調整、再生中の音声出力デバイス切替、複数窓視聴時の排他音声フォーカス（アクティブ窓以外を自動ミュート）、A/V 音ズレ補正、アスペクト比／黒帯クロップ／ズーム・ハードウェアデコード切替、ミニプレイヤー（PiP 風小窓）モード、スクリーンショット（ファイル保存／保存先変更／クリップボードコピー）・低遅延再生・BBS スレッド表示（クリック引用・アンカー参照プレビュー・URL 起動・次スレ自動検出・簡易 NG・選択テーマ追従）、コメント OSD 切替および「掲示板を横に常に表示」サイドパネル対応）。
  - 録画中チャンネルのリアルタイム**追っかけ再生**（頭出し・一時停止/再開・シークバー・倍速切替・最新位置ジャンプ）および録画済みファイル（`.flv` / `.mp4`）の見逃し再生、再生中の指定区間からの**無劣化 MP4 クリップ切り出し**に対応。
  - 内蔵プレイヤー未導入時や設定に応じて外部プレイヤー（`PCRPlayer64.exe` / `DSPlayer` / 任意のプレイヤー＋カスタム引数テンプレート `NOVA_PCRPLAYER_ARGS`）を利用可能。詳細手順は [内蔵 FLV プレイヤーのセットアップ（Windows x64）](docs/internal-flv-player-setup-ja.md) を参照してください。
- **手動・自動録画とタイムシフト管理・MP4 変換**
  - FLV タイムスタンプ正規化およびデコード可能開始点検出に対応した手動／ルールベース自動録画、録画履歴／ライブラリ／ルール編集 UI を統合。
  - 録画ルールごとの**タイムシフト保管**（保持期限・最大合計容量による安全な自動削除、右クリックからの「永久保存に昇格」、ライブラリからの除外整理）および純 C# による**無劣化 MP4 変換（リマックス）**（Enhanced FLV（AV1・HEVC・VP9・VVC・Opus・FLAC）および録画完了後の自動 MP4 変換オプション含む）に対応。
- **OBS 配信取り込み（Enhanced RTMP v2 対応）と公開支援**
  - ループバック RTMP / Enhanced RTMP v2（AV1・HEVC・VP9・VP8・VVC・Opus・FLAC 等、PeerCastStation 9.0.0 互換／Classic AVC・AAC 互換維持）→ FLV → PCP 配信ホスト、自局配信のローカル直接再生・録画、配信中のチャンネル情報リアルタイム更新（YP・下流ピア即時反映）、OBS ブラウザソース向けオーバーレイ出力（ループバック HTTP / SSE・背景透過・BBS コメント連携）、配信プリセット管理、YP アナウンス、UPnP IGD / NAT-PMP によるポート自動開放、ポート開放確認およびスマートリレー Phase 3（WAN 表示・リレーツリー色分け）。
- **日本語 UI・自動更新・バックアップ・設定移行**
  - ライト／ダーク／システム設定追従テーマに対応したモダン GUI（再起動なし即時切替・テーマ対応タイトルバー／スクロールバー・チャンネル名／詳細省略時のマウスオーバーツールチップ対応）、`PerMonitorV2` 高 DPI スケーリング、一覧／詳細スプリッター高さ復元、日本語統合設定画面（「外観」カテゴリ含む）、任意音声ファイル対応の通知音再生、タスクトレイ常駐／最小化トレイ収納、アプリ内ワンクリック自動更新（SHA-256 検証付き）、ローカル HTTP 検証・YP SSRF 対策・暗号論的ランダム RTMP ストリームキー等のセキュリティ強化。
  - 設定・YP・お気に入り・NG・フィルタ・録画ルール・配信プリセット・チャンネル別音量記憶の一括 ZIP バックアップ／復元（復元前自動退避・ロールバック対応）および **PeCaRecorder（`PeCaRecorder.ini` / `Filter.ini`）からの設定インポーター**。

---

## インストール方法（Windows x64）

- **対応環境**: Windows 10 / 11（64bit / x64）
- **入手先**: [GitHub Releases](https://github.com/Matsuda7144/PeerCast-Nova/releases/latest)

### 配布ファイルの選び方

| ファイル名 | 内容とおすすめ対象 |
| --- | --- |
| `PeerCast-Nova-0.8.1-win-x64-setup.exe` | **インストーラー版（推奨）** — .NET ランタイム同梱。ウィザードに従って導入できます。 |
| `PeerCast-Nova-0.8.1-win-x64-self-contained.zip` | **Self-Contained 版 ZIP** — インストール不要。.NET ランタイム同梱で展開してすぐ使えます。 |
| `PeerCast-Nova-0.8.1-win-x64-portable.zip` | **Portable 版 ZIP** — .NET 10 デスクトップランタイム導入済み環境向けの軽量版（診断用 PDB 同梱）。 |
| `PeerCast-Nova-0.8.1-win-x64-symbols.zip` | Self-Contained 版向けの診断用デバッグシンボル（PDB）。 |
| `SHA256SUMS.txt` | 各配布ファイルの SHA-256 チェックサム一覧。 |

### 導入手順

- **インストーラー版を使う場合**:
  1. `PeerCast-Nova-0.8.1-win-x64-setup.exe` をダウンロードして実行します。
  2. 画面の指示に従ってインストール先などを選び、完了後に **PeerCast Nova** を起動します。
- **ZIP 版を使う場合**:
  1. `PeerCast-Nova-0.8.1-win-x64-self-contained.zip`（または `portable.zip`）をダウンロードし、任意のフォルダーへ展開します。
  2. 展開したフォルダー内の `Nova.App.exe` を起動します。

### 補足事項

- **Windows SmartScreen の警告について**: 配布バイナリはコード署名されていないため、初回起動時に「Windows によって PC が保護されました」と表示される場合があります。内容をご確認のうえ「詳細情報」→「実行」から起動してください。
- **ハッシュ検証（PowerShell 例）**:
  ```powershell
  Get-FileHash .\PeerCast-Nova-0.8.1-win-x64-setup.exe -Algorithm SHA256
  ```
  出力されたハッシュ値が `SHA256SUMS.txt` の該当行と一致することを確認できます。
- **アプリ内からの更新確認・ワンクリック更新**: **設定 → 更新 → 更新を確認** から新しいバージョンを確認し、SHA-256 検証付きで自動ダウンロード・更新起動を行えます。

---

## 使い方

### 1. 初期設定（YP 登録・プレイヤー準備）

1. **Yellow Pages（YP）を登録する**
   - 画面の **設定 → YP** を開き、**新規** から利用したい YP を追加して **有効 / 無効** で有効化します。
   - **保存** を押すとチャンネル一覧に取得されたチャンネルが表示されます。
   - PeCaRecorder をお使いの場合は、**設定 → バックアップ → PeCaRecorder からインポート…** から `PeCaRecorder.ini` / `Filter.ini` をプレビュー付きで安全に取り込めます（適用前に自動バックアップを作成します）。
2. **再生プレイヤーを準備する**
   - **設定 → 再生** を開きます。
   - **内蔵プレイヤー** を使う場合は、**公式 libmpv を自動導入** を押すか、入手済みの `libmpv-2.dll` を **参照…** で指定します（`libmpv` のみで動作し、FFmpeg の別途導入は不要です。詳細手順: [内蔵 FLV プレイヤーのセットアップ（Windows x64）](docs/internal-flv-player-setup-ja.md)）。
   - 外部プレイヤーを使う場合は **外部プレイヤー** を選び、`PCRPlayer64.exe` や `DSPlayer` 等の実行ファイルを **参照…** で指定します（必要に応じてカスタム引数も設定可能）。
   - 設定後、**保存** を押します。

### 2. チャンネル視聴・並び替え・お気に入り・通知・NG/フィルタ

- **視聴する**: チャンネル一覧から視聴したいチャンネルを選択して **再生** を押します（右クリックメニューからも操作できます）。内蔵 `libmpv` プレイヤーでは、映像右クリックメニュー／スレッドバーメニュー／`C` キーから「**掲示板を横に常に表示**」をオン／オフでき、スプリッターのドラッグでパネル幅を調整・記憶できます。
- **ミニプレイヤー（PiP 風小窓）で視聴する**: 内蔵 `libmpv` プレイヤーで映像右クリックメニュー／`P` キー／マウスジェスチャー（ミドルクリック等）を使うと、枠なし・最前面固定のコンパクト表示へ切り替えられます（`P` / `Esc` / 映像ダブルクリック／右上ホバーボタンで元のサイズ・位置へ復帰）。
- **映像・音声コントロールを使う**: 内蔵 `libmpv` プレイヤーの右クリックメニューまたはショートカットから、A/V 音ズレ補正（`A` / `Shift+A`）、アスペクト比切替（`G`）、黒帯カット（`K`）、ズーム（`Z` / `Shift+Z` / `0` リセット）、ハードウェアデコード切替、スナップショット保存（`S`）・クリップボードコピー（`Shift+S`）・保存先変更、複数窓視聴時の「アクティブ窓以外を自動ミュート」を利用できます。
- **一覧を並び替える・視聴履歴を使う**: チャンネル一覧の列見出しをクリックしてソートでき、ソート順は終了後も自動保持されます。再生開始に成功したチャンネルは自動で記録され、**視聴中** タブ上部の「**視聴中 / 視聴履歴**」切替からワンクリック再視聴や個別／一括削除を行えます。
- **お気に入り・NG・フィルタ・通知を設定する**:
  - よく見るチャンネルをお気に入りに登録すると **お気に入り** タブから素早くアクセスでき、グループ分類・グループ絞り込みや右クリックからのチャンネル別通知音設定も行えます。
  - 左ペインの **「NG」「フィルタ」** タブ（およびチャンネル右クリックメニュー）から、PeCaRecorder 準拠の NG・ハイライト色設定・通知抑止ルールを管理できます。
  - **設定 → 通知** では、新着・お気に入り通知のオン／オフに加え、通知音に任意の音声ファイル（MP3 / M4A / FLAC / OGG / WAV 等）を **参照…** で指定できます。**通知音テスト** で再生確認、**既定音に戻す** で初期状態に戻せます。
- **外観テーマを切り替える**: **設定 → 外観** から「ダーク（既定）」「ライト」「システム設定に追従」をアプリ再起動なしで即座に切り替えられます（メイン画面・各種サブダイアログ・内蔵プレイヤーの BBS 領域へリアルタイム反映されます）。

### 3. 録画（手動録画・追っかけ再生・タイムシフト管理・クリップ切り出し）

- **手動録画・追っかけ再生**: チャンネルを選択した状態で **録画** を押すと録画を開始し、**録画停止** で終了します。録画中のチャンネルは **追っかけ再生** から内蔵 `libmpv` プレイヤーで頭出し・一時停止・シーク・倍速再生を行えます。
- **自動録画とタイムシフト保管**: **録画** タブから録画履歴・ライブラリの再生／確認や、録画ルールの **新規作成 / 編集 / 有効・無効 / 上へ・下へ**（優先順変更）を行えます。ルール編集で保管方法を「タイムシフト（自動削除）」に設定した録画は `<録画保存先>\Timeshift` に保存され、期限・容量超過時に古いものから自動削除されます（右クリックから **永久保存に昇格**／**ライブラリから削除** も可能）。
- **無劣化 MP4 変換・クリップ切り出し**:
  - 録画ライブラリや録画履歴の `.flv` ファイルを右クリックし、**MP4 に変換（無劣化）** を選ぶと、FFmpeg などの外部ツール不要で再エンコードなし・高速に `.mp4`（FastStart 対応）へ変換できます。変換後の `.mp4` もライブラリからそのまま再生できます。
  - 内蔵 `libmpv` プレイヤーでの録画ファイル再生・追っかけ再生中に `I` キー（開始点）・`O` キー（終了点）・`E` キー（無劣化 MP4 書き出し）・`X` キー（クリア）、または映像右クリックメニュー「**クリップ切り出し (無劣化 MP4)**」から、指定区間を再エンコードなしで切り出せます。
- **保存先・タイムシフト設定の変更**: **設定 → 録画・保存先** から録画ファイルの保存先フォルダー（既定: `%USERPROFILE%\Videos\PeerCast Nova\Recordings`）とタイムシフト保持期間（時間）・最大容量（GB）を変更できます（`0` で無制限）。

### 4. OBS 配信とネットワーク・リレー設定

- **OBS Studio から配信する**:
  - **配信** タブで配信設定（チャンネル名・ジャンル・YP アナウンス等）を確認・設定し、表示されるローカル RTMP 接続先・ストリームキーを OBS Studio に設定して配信を開始します。配信中のメタデータ変更は保存時に YP および接続中の下流ピアへリアルタイム反映されます。
  - **配信** タブ基本設定カード右上の **「プリセット ▾」** から、チャンネル名・ジャンル・YP 設定などの組み合わせを名前付きプリセットとして保存・ワンクリック切替できます。
  - **配信** タブ下部の **「OBS オーバーレイ…」** から、OBS ブラウザソース向けのステータス／BBS コメント背景透過オーバーレイ（ループバック HTTP / SSE）の有効化・URL コピー・テーマ切替・ブラウザプレビューを行えます。
- **通信・ポート開放・リレー確認**:
  - **設定 → 通信** で受信ポート、IPv6、スマートリレー WAN 設定、UPnP IGD / NAT-PMP によるポート自動開放を設定し、**ポート開放確認** で疎通を確認できます。
  - **リレーツリー** タブでは、現在接続中の上流・下流ピアのリレー状態や WAN 状況を視覚的に確認できます。

### 5. バックアップ・復元（設定移行）

- **一括 ZIP バックアップ／復元**: **設定 → バックアップ** から、基本設定・YP・お気に入り・NG・フィルタ・録画ルール・配信プリセット・チャンネル別音量記憶を 1 つの ZIP ファイルへ書き出し／復元できます（復元時は自動退避とロールバックに対応し、外部プレイヤー・`libmpv` パスが含まれる場合は確認ダイアログで警告します）。
- **PeCaRecorder からの移行**: 同じく **設定 → バックアップ → PeCaRecorder からインポート…** から `PeCaRecorder.ini` / `Filter.ini` をプレビュー付きで安全に取り込めます。

---

## 設定・ログ・データの保存先と起動オプション

実行時の設定ファイルや状態データ・ログは、原則として以下に保存されます。

- **メインデータディレクトリ**: `%LOCALAPPDATA%\PeerCast Nova\`
  - 基本／ネットワーク／録画設定: `settings.json`
    - 旧バージョンで使用していた `%LOCALAPPDATA%\PeerCast\Nova\settings.json` が存在する場合は、初回読み込み時に自動でフォールバック読み込みし、設定保存時に `%LOCALAPPDATA%\PeerCast Nova\settings.json` へ移行します。
  - お気に入り・通知・YP・接続・再生・配信プリファレンス・ウィンドウ配置（一覧ソート順含む）・視聴履歴（`watch-history.json`）・配信プリセット（`publishing-presets.json`）・録画履歴／ルール等も同じディレクトリに保存されます。
  - ローカル OBS RTMP 取り込み用のストリームキーはプロファイル単位で暗号論的にランダム生成され、`publishing-stream-key.txt` に保存されます（外部へ共有しないようご注意ください）。
  - アプリケーションログ: `%LOCALAPPDATA%\PeerCast Nova\logs\nova.log`

既定の録画保存先は `%USERPROFILE%\Videos\PeerCast Nova\Recordings`（`MyVideos` 未定義時は `%LOCALAPPDATA%\PeerCast Nova\Recordings`）で、設定画面から変更できます。

起動時オプションや環境変数の例:

```powershell
# 外部プレイヤーや libmpv を一時指定して起動
Nova.App.exe --libmpv-library "C:\path\libmpv-2.dll"
Nova.App.exe --pcrplayer-executable "C:\path\PCRPlayer64.exe"

# ポート自動開放を一時有効化して起動
$env:NOVA_AUTO_PORT_MAPPING = "on"
dotnet run --project src/Nova.App
```

---

## プロジェクトの方針

| 方針 | 内容 |
| --- | --- |
| P2P First | 中央サービスに依存せず、既存のピアネットワーク上で受信・リレーできることを優先します。 |
| Simplicity / Lightweight | 必要な機能と依存関係に絞り、使い方と障害追跡をシンプルにします。 |
| Compatibility | PeerCastStation との互換性を重視し、独自の必須 wire protocol を導入しません。 |
| Open / Community | Apache-2.0 の下で設計資料・検証記録を公開し、コミュニティが参加しやすい形を保ちます。 |
| Core / UI Separation | ネットワーク・配信・録画コアを UI から分離し、独立したテスト可能性を維持します。 |

---

## 開発者向け情報（ビルド・テスト・パッケージング）

### 必要環境

- **.NET 10 SDK**
- **Windows**（`Nova.App` GUI の実行・発行時。コアライブラリとクロスプラットフォームテストは Linux でも実行可能）

### ソリューション構成とビルド・テスト

デスクトップアプリ本体およびコアライブラリ・テストを含む構成は [PeerCast-Nova.sln](PeerCast-Nova.sln) でビルド・検証できます。

開発・検証時は [scripts/verify.ps1](scripts/verify.ps1) を使用すると、`Nova.App.exe` 起動中でも安全な隔離ビルドでフォーマット確認・Release ビルド・テストを一括実行できます。

```powershell
# 推奨: 全件検証（フォーマット確認 + Release ビルド + 全テスト）
pwsh -File scripts/verify.ps1

# 対象を絞った高速検証（開発・デバッグ時）
pwsh -File scripts/verify.ps1 -Filter "<テストフィルタ>"

# 個別コマンドで実行する場合
dotnet restore PeerCast-Nova.sln
dotnet build PeerCast-Nova.sln -c Release --no-restore
dotnet test PeerCast-Nova.sln -c Release --no-build --no-restore
dotnet format PeerCast-Nova.sln --verify-no-changes --no-restore
```

### 配布・パッケージング

Windows x64 向けに 2 種類の発行プロファイルを用意しています。

- **Portable（.NET 10 ランタイム別途必要・診断用 PDB 同梱）**: [WindowsPortable.pubxml](src/Nova.App/Properties/PublishProfiles/WindowsPortable.pubxml)
- **Self-Contained（ランタイム同梱・診断用 PDB 別パッケージ化対応）**: [WindowsSelfContained.pubxml](src/Nova.App/Properties/PublishProfiles/WindowsSelfContained.pubxml)

```powershell
# Portable 版の発行
dotnet publish src/Nova.App/Nova.App.csproj -p:PublishProfile=WindowsPortable -o artifacts/publish-portable

# Self-Contained 版の発行
dotnet publish src/Nova.App/Nova.App.csproj -p:PublishProfile=WindowsSelfContained -o artifacts/publish-self-contained
```

`v*` タグのプッシュまたは手動トリガーにより、[release.yml](.github/workflows/release.yml) が Portable ZIP・Self-Contained ZIP・PDB シンボル ZIP・Inno Setup インストーラー・`SHA256SUMS.txt` を自動生成します。

---

## ドキュメントと設計資料

- [ナビゲーション (NAVIGATION.md)](NAVIGATION.md)
- [ロードマップ (ROADMAP.md)](ROADMAP.md)
- [変更履歴 (CHANGELOG.md)](CHANGELOG.md)
- [プロジェクト憲章 (PROJECT_CHARTER.md)](docs/PROJECT_CHARTER.md)
- [設立の想い (FOUNDING.md)](docs/FOUNDING.md)
- [セキュリティポリシー (SECURITY.md)](SECURITY.md)
- [システムアーキテクチャ](docs/architecture/PCN-0004-SYSTEM-ARCHITECTURE.md)
- [Solution と project 構成](docs/architecture/PCN-0005-SOLUTION-STRUCTURE.md)
- [Control plane と data plane](docs/architecture/CONTROL-AND-DATA-PLANES.md)
- [NAT ポートマッピング基盤](docs/architecture/NAT-PORT-MAPPING-FOUNDATION.md)
- [PeerCastStation 互換性計画](docs/protocol/PCP-COMPATIBILITY-PLAN.md)
- [Protocol と Relay の検証記録](docs/protocol/PCP-RELAY-COMPATIBILITY.md)
- [設計判断記録 (ADR)](docs/adr)
- [実装・検証レビュー (PCN)](docs/reviews)

---

## ライセンスと外部ランタイム

PeerCast Nova のソースコードは [Apache License 2.0](LICENSE)（および [NOTICE](NOTICE)）の下で提供されています。

- **内蔵プレイヤー（`libmpv`）**: 外部ランタイムとして扱い、既定の Nova 配布物にはバイナリを同梱しません。利用時は **設定 → 再生** から公式 LGPL 版 `libmpv` を自動導入するか、手元の `libmpv-2.dll` を指定してください（詳細: [内蔵 FLV プレイヤーのセットアップ（Windows x64）](docs/internal-flv-player-setup-ja.md)）。
- **FFmpeg について**: 通常の視聴・追っかけ再生・録画・配信では **FFmpeg の別途導入は不要**です（`libmpv` 単体でデコードまで完結します）。リポジトリ内および配布物に含まれる FFmpeg 関連の法務資料は、外部ランタイム利用時のライセンス境界を定める方針文書です（[FFmpeg External Runtime Compliance Policy](docs/legal/FFMPEG-EXTERNAL-RUNTIME-COMPLIANCE.md) / [THIRD-PARTY-LICENSES/FFmpeg/NOTICE.md](THIRD-PARTY-LICENSES/FFmpeg/NOTICE.md)）。
