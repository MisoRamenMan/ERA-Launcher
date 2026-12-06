# ビルド: build\DRIVES.BIN (ドライブ確認ツール), build\FDDLINK.BIN (DSK <-> FDD), build\ERALauncher.exe (Windows アプリ)
#  ソースの文字列に書いた半角カナは、MSX の文字コード (Shift_JIS の 1 バイト文字と同じ) に変換してからアセンブルする
#  -Test を付けると、続けてテスト (tests\run-tests.ps1) も実行する
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force build | Out-Null
$sjis = [Text.Encoding]::GetEncoding(932)

# include するファイル (src\*.inc) も同じく変換して build\ に置く (アセンブルするファイルと同じフォルダが先に探される)
foreach ($inc in Get-ChildItem src\*.inc) {
    $text = [IO.File]::ReadAllText($inc.FullName, [Text.Encoding]::UTF8)
    foreach ($m in [regex]::Matches(($text -replace '(?m);.*$', ''), '"[^"\r\n]*"')) {
        if ($sjis.GetByteCount($m.Value) -ne $m.Value.Length) { throw "src\$($inc.Name): 文字列に全角文字があります: $($m.Value)" }
    }
    [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot "build\$($inc.Name)"), $sjis.GetBytes($text))
}

foreach ($name in 'drives', 'fddlink', 'airfd', 'airdesk') {
    $src = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "src\$name.asm"), [Text.Encoding]::UTF8)
    # 文字列 ("...") の中に全角文字があったら止める (MSX では 1 バイトずつ表示するため)
    $n = 0
    foreach ($line in $src -split "`n") {
        $n++
        foreach ($m in [regex]::Matches(($line -replace ';.*$', ''), '"[^"]*"')) {
            if ($sjis.GetByteCount($m.Value) -ne $m.Value.Length) { throw "src\$name.asm の $n 行目: 文字列に全角文字があります: $($m.Value)" }
        }
    }
    $tmp = "build/$name.sjis.asm"
    [IO.File]::WriteAllBytes($tmp, $sjis.GetBytes($src))
    & .\tools\sjasmplus\sjasmplus.exe --nologo --msg=war --inc=src "--lst=build/$name.lst" "--sym=build/$name.sym" $tmp
    if ($LASTEXITCODE -ne 0) { throw "assemble failed: $name" }
}
# ランチャーの診断版 (アプリには入れない): AIRDIAG.BIN = SCREEN 0 で 1 歩ずつ表示、AIRDIAG7.BIN = いつもの順 (先に SCREEN 7) で表示
& .\tools\sjasmplus\sjasmplus.exe --nologo --msg=war --inc=src -DDIAG -DDIAGTXT "--lst=build/airdiag.lst" "--sym=build/airdiag.sym" build/airdesk.sjis.asm
if ($LASTEXITCODE -ne 0) { throw "assemble failed: airdiag" }
& .\tools\sjasmplus\sjasmplus.exe --nologo --msg=war --inc=src -DDIAG "--lst=build/airdiag7.lst" "--sym=build/airdiag7.sym" build/airdesk.sjis.asm
if ($LASTEXITCODE -ne 0) { throw "assemble failed: airdiag7" }
# Windows アプリ (ランチャーの BASIC と FDDLINK.BIN を埋め込む)。.NET Framework 4.x 付属の csc を使う
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$icon = if (Test-Path app\ERALauncher.ico) { '/win32icon:app\ERALauncher.ico' } else { $null }
& $csc /nologo /codepage:65001 /target:winexe /optimize+ /out:build\ERALauncher.exe $icon `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll `
    /resource:src\AIRDESK.BAS,AIRDESK.BAS /resource:src\AUTOEXEC.BAS,AUTOEXEC.BAS /resource:build\FDDLINK.BIN,FDDLINK.BIN /resource:src\AIRPC.BAS,AIRPC.BAS /resource:build\AIRFD.BIN,AIRFD.BIN /resource:build\AIRDESK.BIN,AIRDESK.BIN `
    app\MainForm.cs app\AirDeskCore.cs app\PcShare.cs
if ($LASTEXITCODE -ne 0) { throw "ERALauncher.exe build failed ($LASTEXITCODE)" }

foreach ($f in 'DRIVES.BIN', 'FDDLINK.BIN', 'AIRFD.BIN', 'AIRDESK.BIN', 'ERALauncher.exe') { Write-Host ("{0} {1} バイト" -f $f, (Get-Item "build\$f").Length) }

if ($Test) {
    & (Join-Path $PSScriptRoot 'tests\run-tests.ps1')
    if ($LASTEXITCODE -ne 0) { exit 1 }
}
