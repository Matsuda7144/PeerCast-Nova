# ADR-0496: PeCaRecorder 設定インポーター（Core / UI 分離およびバイナリ解析仕様）

ステータス: 採用（実装対象）

## 背景 (Context)

PeCaRecorder からの移行ユーザーは、既存の Yellow Pages (`PeCaRecorder.ini`) や NG・お気に入り・フィルタ設定 (`Filter.ini`) を手作業で再登録することなく PeerCast Nova へ引き継ぎたいというニーズがある。
一方で、外部 INI ファイルは Shift_JIS (CP932) で記述されており、破損したチェックサム・不正な URL・未存在のローカルパス・巨大な正規表現・Win32 固有のバイナリ構造（`WritePrivateProfileStruct` 形式）を含む可能性があるため、安全かつ冪等にインポートできる設計が必要である。

## 決定 (Decision)

### 1. スコープ境界
- **対象は PeCaRecorder のみ**とする（`PeCaRecorder.ini` および `Filter.ini`）。PeerCastStation からの移行機能は実装しない。
- **フォルダ選択または個別ファイル選択**に対応し、フォルダ選択時は同階層の `PeCaRecorder.ini` と `Filter.ini` を大文字小文字を区別せず自動検出する。
- **`Visual.ini` は意図的に非対象**とする（Win32 `LOGFONT` バイナリおよび PeCaRecorder 独自カラム書式が中心であり、UI 崩れや保守負債を避けるため自動検出・読み込みを行わない）。
- `PeCaRecorder.ini` の非対象セクション（`[Version]`, `[Tab]`, `[ShutDown]`, `[Window]`, `[PeerCast]`, `[Browser]`, `[Search]`, `[List]`, `[Operation]`, `[Network]`, `[Reserve]`）は無視し、エラーとしない。

### 2. Core / UI 分離（3 段階パイプライン）
`Nova.Core`（名前空間 `PeerCast.Nova.Core.Import`）に UI 非依存の 3 段階パイプラインを配置し、`ISettingsImportTarget` インターフェースを介して `Nova.App` 側の設定ストアへ接続する。
1. **抽出・解析 (`PeCaRecorderImportSource`)**: 入力 INI ファイルを読み込み、中間モデル `ImportCandidateBundle` と診断情報 `IReadOnlyList<ImportDiagnostic>` を生成する。
2. **差分計画・ドライラン (`SettingsImportPlanner`)**: 現行設定スナップショット (`CurrentNovaSettingsSnapshot`) と照合し、`Add` / `SkipDuplicate` / `Conflict` / `Unsupported` を分類した `ImportPlan` を生成する。既定は既存設定を壊さない追加マージ（既存優先）。
3. **安全な適用 (`SettingsImportApplier`)**: 適用対象が 1 件以上ある場合、必ず適用前に `ISettingsImportTarget.CreateBackupAsync` でタイムスタンプ付きバックアップを作成し、失敗時は適用を行わない。ユーザーが選択したカテゴリのみをマージ保存する。

### 3. 文字コード判定およびセキュリティ境界
- **ファイルサイズ上限**: 1 ファイルあたり 4MB (`4 * 1024 * 1024` バイト) を上限とし、超過時は読み込まずエラーを報告する。
- **文字コード判定順序**: BOM 判定（UTF-8 BOM / UTF-16 LE / UTF-16 BE）→ 厳密な UTF-8 検証 (`throwOnInvalidBytes: true`) → CP932 (Shift_JIS) フォールバックの順でデコードする。
- **読み込み時の副作用禁止**: INI の解析・ドライラン中に外部プロセス起動、ディレクトリ作成、ネットワーク接続を行わない。
- **URL 制限**: `SECURITY.md` に準拠し、`http://` および `https://`（UserInfo なし、制御文字なし）のみを許可する。`ttp://` やスキーム省略 URL は自動補完せず `Unsupported` 相当でスキップする。末尾の余分な空白・スラッシュ（例: `http://example.com/yp/ /`）は安全に正規化し、診断警告を記録する。
- **正規表現検証と ReDoS 耐性**: `Filter.ini` の `wsSearch` / `wsAndSearch` は正規表現モード（最大 8192 文字）として扱い、取り込み時に `TimeSpan.FromMilliseconds(200)` のタイムアウト付き `Regex` 構文検証を通す。不正な正規表現や上限超過は `Unsupported` として隔離する。

### 4. Win32 `WritePrivateProfileStruct` および `Filter.ini` バイナリ解析仕様
- **`WritePrivateProfileStruct` デコード**:
  - 16 進文字列をバイト列へ変換し、末尾 1 バイトが `payload` 全バイトの加算下位 8 ビット（`sum(payload) & 0xFF`）と一致することを検証する。
  - 長さ不足・奇数長・非 16 進文字・チェックサム不一致のエントリは例外を投げず、`ImportDiagnostic` に警告を記録してスキップする。
- **Win32 `COLORREF` 変換**:
  - `0x00BBGGRR` 形式を `#RRGGBB` 形式へ変換する。
- **`stValues`（`nFilterVer=39`: ペイロード 96 バイト + チェックサム 1 バイト）**:
  - `offset 0..3` (`uint32` LE):
    - `bit 0` (`0x00000001`): フィルタ有効 (`IsEnabled`)
    - `bit 1` (`0x00000002`): お気に入りリストに追加 (`AddToFavorites`)
    - `bit 2` (`0x00000004`): ダウンロードリストに追加（Nova 非対応のため警告記録）
    - `bit 3` (`0x00000008`): 無視 (`Ignore` / NG)。NG フラグまたは `wsName == "NG"` の場合は NG 側へ振り分け、`AddToFavorites` は `false` に正規化する。
    - `bit 4..18`: 15 対象フィールド（`bit 4` チャンネル名、`bit 5` ジャンル、`bit 6` 詳細、`bit 7` コメント、`bit 8` アーティスト、`bit 9` タイトル、`bit 10` アルバム、`bit 11` YP名、`bit 12` YPURL、`bit 13` コンタクトURL、`bit 14` トラックコンタクトURL、`bit 15` タイプ、`bit 16` ステータス、`bit 17` ID、`bit 18` TIP）。※ `GenesisChannelFilterFields` とは `Status` / `ChannelId` のビット位置が逆であるため、シフトキャストせず明示的に 1 対 1 変換する。
    - `bit 19..20`: 大文字小文字オプション（両方 1 なら `IgnoreCase = true`、両方 0 なら `IgnoreCase = false`、片方のみ 1 なら既定値 `true` へフォールバックし警告記録）。
    - `bit 27` (`0x08000000`): 通知アラーム音有効フラグ候補。
    - 既知マスク (`0x2D9FFFFF`) 以外の未知ビットが立っている場合や、`offset 20..95` に非ゼロバイトがある場合は推測で適用せず既定値へフォールバックし、`ImportDiagnostic` に警告を記録する。
  - `offset 4..7` (`uint32` LE): `bTextColor`、`offset 8..11` (`uint32` LE): `crTextColor`
  - `offset 12..15` (`uint32` LE): `bBGColor`、`offset 16..19` (`uint32` LE): `crBGColor`
- **`dwAndSearch`（ペイロード 4 バイト + チェックサム 1 バイト）**:
  - `wsAndSearch` が空の場合は AND 条件なしとみなす。非空の場合は `bit 0`（AND 有効）と `bit 1..15` の対象フィールドを明示変換し、上位の未知ビットがあれば警告を記録する。

### 5. 冪等性とバックアップ
- **YP の重複判定**: 正規化済み URL（`scheme://host[:non-default-port]/path`、小文字、末尾 `/index.txt` を `/` に正規化）をキーとして既存設定およびバッチ内の重複を判定する。
- **フィルタ・NG の重複判定**: `(IsIgnoreNg, AddToFavorites, BasicSearch, AndSearch, TextColorHex, BackgroundColorHex)` の複合キーで判定し、同一ファイルの再インポートで増殖しない（2 回目は全件 `SkipDuplicate`）。
- **適用前バックアップ**: `NovaBackupService` により `backups/auto-before-pecarecorder-import-yyyyMMdd-HHmmss.zip` へ現行設定一式を退避してから適用する。

## 影響 (Consequences)
- PeCaRecorder ユーザーは既存設定を安全かつプレビュー付きで移行でき、再実行しても重複しない。
- `Visual.ini` や未確定の `Filter.ini` 数値条件領域は推測適用されないため、誤動作を防ぎつつ診断ログでユーザーへ明示できる。
