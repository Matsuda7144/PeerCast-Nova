param(
    [string]$Filter = "",
    [string]$Project = "",
    [string]$Configuration = "Release",
    [switch]$SkipFormat,
    [switch]$IncludeFormat,
    [switch]$ForceIsolatedArtifacts
)

$ErrorActionPreference = "Stop"

# dotnet コマンドの実行と終了コード検証
function Invoke-DotNet {
    param(
        [Parameter(Mandatory = $true, Position = 0)]
        [string[]]$Arguments
    )

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') が終了コード $LASTEXITCODE で失敗しました。"
    }
}

# 環境変数 LIB 内の存在しないディレクトリのみをプロセス内で除外（CS1668 回避）
function Remove-InvalidLibrarySearchPaths {
    param(
        [AllowNull()]
        [string]$Value
    )

    if ([string]::IsNullOrWhiteSpace($Value)) {
        return $Value
    }

    $validPaths = [System.Collections.Generic.List[string]]::new()
    foreach ($entry in $Value -split ';') {
        $path = $entry.Trim()
        if ([string]::IsNullOrWhiteSpace($path)) {
            continue
        }
        if (Test-Path -LiteralPath $path -PathType Container) {
            $validPaths.Add($path)
        }
    }

    return $validPaths -join ';'
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET SDK が PATH に見つかりません。.NET 10 SDK をインストールしてください。"
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$originalLib = $env:LIB
Push-Location $repoRoot

try {
    $env:LIB = Remove-InvalidLibrarySearchPaths $originalLib

    $target = if ([string]::IsNullOrWhiteSpace($Project)) { "PeerCast-Nova.sln" } else { $Project }

    # Nova.App.exe は強制終了せず、起動中または指定時は一時出力先へ隔離する
    $novaRunning = $null -ne (Get-Process -Name "Nova.App" -ErrorAction SilentlyContinue)
    $useIsolated = $novaRunning -or $ForceIsolatedArtifacts
    $artifactsPath = Join-Path $repoRoot "artifacts\verify-tmp"
    if ($useIsolated) {
        Write-Host "Nova.App 実行中（または隔離指定）のため --artifacts-path artifacts/verify-tmp を使用します。"
    }

    # 1. フォーマット検証（Filter 指定時は既定で省略）
    $runFormat = (-not $SkipFormat) -and ([string]::IsNullOrWhiteSpace($Filter) -or $IncludeFormat)
    if ($runFormat) {
        $formatArgs = @("format", "PeerCast-Nova.sln", "--verify-no-changes")
        if (Test-Path -LiteralPath "src/Nova.App/obj/project.assets.json") {
            $formatArgs += "--no-restore"
        }
        Invoke-DotNet $formatArgs
    }

    # 2. ビルド（警告・エラーのみ表示）
    $buildArgs = @("build", $target, "-c", $Configuration, "--nologo", "-v", "quiet")
    if ($useIsolated) {
        $buildArgs += @("--artifacts-path", $artifactsPath)
    }
    Invoke-DotNet $buildArgs

    # 3. テスト（最小出力）
    $testArgs = @("test", $target, "-c", $Configuration, "--no-build", "--nologo", "--verbosity", "minimal")
    if ($useIsolated) {
        $testArgs += @("--artifacts-path", $artifactsPath)
    }
    if (-not [string]::IsNullOrWhiteSpace($Filter)) {
        $testArgs += @("--filter", $Filter)
    }
    Invoke-DotNet $testArgs

    Write-Host "[OK] 検証完了 (Config=$Configuration, Target=$target, Isolated=$useIsolated)"
}
finally {
    if ($null -eq $originalLib) {
        Remove-Item Env:LIB -ErrorAction SilentlyContinue
    }
    else {
        $env:LIB = $originalLib
    }
    Pop-Location
}
