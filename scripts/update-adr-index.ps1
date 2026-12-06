param(
    [switch]$Check
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$adrDir = Join-Path $repoRoot "docs/adr"
$indexPath = Join-Path $adrDir "INDEX.md"

$adrFiles = Get-ChildItem -LiteralPath $adrDir -Filter "ADR-*.md" -File |
    Sort-Object Name

$rows = [System.Collections.Generic.List[string]]::new()
foreach ($file in $adrFiles) {
    $firstLine = Get-Content -LiteralPath $file.FullName -Encoding UTF8 |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Select-Object -First 1

    if ($firstLine -match '^#\s+(ADR-[0-9]{4}):?\s+(.+)$') {
        $id = $Matches[1]
        $title = $Matches[2].Trim().Replace('|', '\|')
    }
    else {
        throw "ADR 見出しの形式が不正です: $($file.Name) ($firstLine)"
    }

    $rows.Add("| [$id]($($file.Name)) | $title |")
}

$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add("# Architecture Decision Records (ADR) Index")
$lines.Add("")
$lines.Add("全 **$($rows.Count)** 件の ADR 一覧です。追加・更新時は以下を実行して再生成してください。")
$lines.Add("")
$lines.Add('```pwsh')
$lines.Add("pwsh -File scripts/update-adr-index.ps1")
$lines.Add('```')
$lines.Add("")
$lines.Add("| ADR | タイトル |")
$lines.Add("| --- | --- |")
foreach ($row in $rows) {
    $lines.Add($row)
}

$expected = ($lines -join "`n") + "`n"

if ($Check) {
    if (-not (Test-Path -LiteralPath $indexPath -PathType Leaf)) {
        Write-Error "docs/adr/INDEX.md が見つかりません。pwsh -File scripts/update-adr-index.ps1 を実行してください。"
        exit 1
    }

    $actual = [System.IO.File]::ReadAllText($indexPath) -replace "`r`n", "`n"
    if (-not [string]::Equals($actual, $expected, [System.StringComparison]::Ordinal)) {
        Write-Error "docs/adr/INDEX.md が最新の ADR 一覧と一致しません。pwsh -File scripts/update-adr-index.ps1 を実行してください。"
        exit 1
    }

    Write-Host "[OK] docs/adr/INDEX.md は最新です ($($rows.Count) 件)。"
    exit 0
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
[System.IO.File]::WriteAllText($indexPath, $expected, $utf8NoBom)
Write-Host "[OK] docs/adr/INDEX.md を更新しました ($($rows.Count) 件)。"
