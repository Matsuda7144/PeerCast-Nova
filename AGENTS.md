# PeerCast-Nova 開発ガイド（AI エージェント向け最小ルール）

## 言語規約
- 返答・計画・ツール要約・コミット・PR・新規コメント／ドキュメントは自然な日本語で統一する。

## リポジトリ構成（`PeerCast-Nova.sln`）
- 本体（`src/`）: `Nova.Foundation`, `Nova.Core`, `Nova.Protocol.Pcp`, `Nova.Network`, `Nova.Windows`, `Nova.App`, `Nova.Playback.Contracts`
- テスト（`tests/`）: `Nova.Foundation.Tests`, `Nova.Core.Tests`, `Nova.Protocol.Pcp.Tests`, `Nova.Network.Tests`, `Nova.App.Tests`
- 主要規約: モダン UI の制御 ID は `GenesisGuiNextAppShellBridge.ControlIds.cs` の `*ControlId` へ集約する。

## プロセス保護（厳守）
- `Nova.App.exe` が起動中でも**絶対に強制終了しない**。
- ビルド／テストは常に `scripts/verify.ps1` を使用する（起動中を検知すると自動で `artifacts/verify-tmp` へ隔離ビルドする）。

## 検証コマンド（省トークン運用）
- **開発・デバッグ中（対象絞り込み）**:
  ```pwsh
  pwsh -File scripts/verify.ps1 -Filter "<テストフィルタ>"
  pwsh -File scripts/verify.ps1 -Project tests/Nova.App.Tests/Nova.App.Tests.csproj -Filter "<テストフィルタ>"
  ```
  - `-Filter` 指定時は `dotnet format` を省略し、ビルド＋対象テストのみ高速実行する。
- **PR 作成前（全件 1 回のみ）**:
  ```pwsh
  pwsh -File scripts/verify.ps1
  ```
  - `dotnet format --verify-no-changes` → `-c Release` ビルド → 全テストを実行する。

## 品質・ビルド契約
- `.NET 10 SDK`（`global.json`）、`TreatWarningsAsErrors=true`、`AnalysisLevel=latest-recommended`（ローカル `CS1668` 対策は `scripts/verify.ps1` が自動処理）。
- ユーザー向け機能・不具合修正時は `CHANGELOG.md` の `## [Unreleased]` のみに追記する。

## Git / PR 運用
- 作業ブランチ → PR → GitHub Actions CI 通過 → squash マージ → `main` 最新化。
- `web` ブランチ（TS/Vite 退避用）には触れない。

## 省トークン指針
- Git 確認は `git status -s` / `git diff --stat` を基本とする。
- 大きいファイルは検索（`rg` 等）で対象行を特定してから範囲読み込みする。
