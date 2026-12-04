# ビルド: build\DRIVES.BIN (ドライブ確認ツール)
#  -Test を付けると、続けて tests\run-tests.ps1 も実行する
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force build | Out-Null

& .\tools\sjasmplus\sjasmplus.exe --nologo --msg=war --lst=build/drives.lst --sym=build/drives.sym src/drives.asm
if ($LASTEXITCODE -ne 0) { throw 'assemble failed' }
Write-Host ("DRIVES.BIN {0} バイト" -f (Get-Item build\DRIVES.BIN).Length)

if ($Test) {
    & (Join-Path $PSScriptRoot 'tests\run-tests.ps1')
    if ($LASTEXITCODE -ne 0) { exit 1 }
}
