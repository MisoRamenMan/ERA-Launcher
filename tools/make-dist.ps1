# 配布用の zip を作る: dist\ERA-Launcher-<版>.zip
#   ERALauncher.exe (MSX 側のランチャー・PCﾌｫﾙﾀﾞ・FDD リンクを同梱)
#   はじめにお読みください.txt (docs\user-guide.txt)
#   LICENSE.md (あれば)
#   usage: .\tools\make-dist.ps1            (ビルドとテストをしてから作る)
#          .\tools\make-dist.ps1 -NoBuild   (今の build\ の中身で作る)
param([switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Environment]::CurrentDirectory = $root

if (-not $NoBuild) {
    & (Join-Path $root 'build.ps1') | Out-Null
    $global:LASTEXITCODE = 0
    $out = & (Join-Path $root 'tests\run-tests.ps1') 6>$null   # 失敗すると exit 1
    if ($LASTEXITCODE -ne 0) { $out | Where-Object { "$_" -match 'FAIL' } | Write-Host; throw 'テストが失敗したので zip を作りません' }
}

# 版はアプリのソースから取る (例: V1.0)
$src = [IO.File]::ReadAllText((Join-Path $root 'app\MainForm.cs'), [Text.Encoding]::UTF8)
if ($src -notmatch 'AppVersion = "([^"]+)"') { throw 'AppVersion が見つかりません' }
$ver = $Matches[1]

$name = "ERA-Launcher-$ver"
$dist = Join-Path $root 'dist'
$dir = Join-Path $dist $name
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
New-Item -ItemType Directory -Force $dir | Out-Null

Copy-Item (Join-Path $root 'build\ERALauncher.exe') $dir
if (Test-Path (Join-Path $root 'LICENSE.md')) { Copy-Item (Join-Path $root 'LICENSE.md') $dir }
# 説明書はメモ帳で読めるよう CRLF + UTF-8 (BOM 付き) にする
$guide = [IO.File]::ReadAllText((Join-Path $root 'docs\user-guide.txt'), [Text.Encoding]::UTF8).Replace("`r`n", "`n").Replace("`n", "`r`n")
[IO.File]::WriteAllText((Join-Path $dir 'はじめにお読みください.txt'), $guide, (New-Object Text.UTF8Encoding $true))

$zip = Join-Path $dist "$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
# 日本語のファイル名が化けないよう UTF-8 で格納し、区切りは zip の決まりどおり "/" にする
$fs = [IO.File]::Open($zip, [IO.FileMode]::CreateNew)
$za = New-Object IO.Compression.ZipArchive($fs, [IO.Compression.ZipArchiveMode]::Create, $false, [Text.Encoding]::UTF8)
try {
    foreach ($f in Get-ChildItem $dir -File) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($za, $f.FullName, "$name/$($f.Name)", [IO.Compression.CompressionLevel]::Optimal)
    }
}
finally { $za.Dispose(); $fs.Dispose() }

$z = [IO.Compression.ZipFile]::OpenRead($zip)
try { $z.Entries | Select-Object FullName, Length | Format-Table -AutoSize | Out-String | Write-Host }
finally { $z.Dispose() }
Write-Host "created $zip ($((Get-Item $zip).Length) bytes)"
