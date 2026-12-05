# ERA Launcher のテスト: BASIC の簡易チェックと、モックの ESERAMair を相手にした airdesk.ps1 の動作確認
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fail = 0
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host "  ok   $what" } else { Write-Host "  FAIL $what" -ForegroundColor Red; $script:fail++ }
}

Write-Host '[BASIC の簡易チェック]'
foreach ($name in 'AIRDESK.BAS', 'AUTOEXEC.BAS') {
    $lines = [IO.File]::ReadAllLines((Join-Path $root "src\$name"), [Text.Encoding]::UTF8) | Where-Object { $_.Trim() }
    $nums = @(); $prev = -1; $okOrder = $true; $okLen = $true
    foreach ($l in $lines) {
        if ($l -notmatch '^(\d+) ') { $okOrder = $false; continue }
        $n = [int]$Matches[1]; if ($n -le $prev) { $okOrder = $false }; $prev = $n; $nums += $n
        if ([Text.Encoding]::GetEncoding(932).GetByteCount($l) -gt 250) { $okLen = $false }
    }
    Check $okOrder "$name 行番号が昇順"
    Check $okLen "$name 行の長さ"
    $missing = @()
    foreach ($l in $lines) {
        $code = ($l -replace '"[^"]*"', '""') -replace "^\d+ '.*", ''
        foreach ($m in [regex]::Matches($code, '(?:GOTO|GOSUB|RESUME|THEN|ELSE)\s+(\d+)')) {
            if ([int]$m.Groups[1].Value -ne 0 -and [int]$m.Groups[1].Value -notin $nums) { $missing += $m.Groups[1].Value }
        }
    }
    Check ($missing.Count -eq 0) "$name 飛び先の行がある $($missing -join ',')"
    $fw = @($lines | Where-Object { [Text.Encoding]::GetEncoding(932).GetByteCount($_) -ne $_.Length })
    Check ($fw.Count -eq 0) "$name 全角文字がない"
}

Write-Host '[airdesk.ps1 とモックの ESERAMair]'
$port = 18181
$mock = Start-Job -ScriptBlock { param($p, $s) & $s -Port $p } -ArgumentList $port, (Join-Path $PSScriptRoot 'mock-eseram.ps1')
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("airdesk-test-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp | Out-Null
try {
    $up = $false
    for ($i = 0; $i -lt 50 -and -not $up; $i++) {
        try { $null = Invoke-WebRequest "http://localhost:$port/fat/status" -UseBasicParsing -TimeoutSec 2; $up = $true } catch { Start-Sleep -Milliseconds 200 }
    }
    if (-not $up) { throw 'モックが起動しません' }
    function Put([string]$n, [byte[]]$b) { $null = Invoke-WebRequest "http://localhost:$port/fat/files/$n" -Method Post -Body $b -UseBasicParsing }
    function Dump { (Invoke-WebRequest "http://localhost:$port/__dump" -UseBasicParsing).Content | ConvertFrom-Json }
    function FileBytes($d, $n) { $v = $d.files.$n; if ($v) { ,[Convert]::FromBase64String($v) } else { $null } }
    function Text($d, $n) { $b = FileBytes $d $n; if ($b) { [Text.Encoding]::GetEncoding(932).GetString($b) } else { $null } }
    $ad = Join-Path $root 'airdesk.ps1'
    function AD { try { & $ad @args -HostName localhost -Port $port *>&1 | Out-String } catch { $_.Exception.Message } }

    # 利用者 (ほかのアプリ) の AUTOEXEC.BAS がある状態から始める
    Put 'AUTOEXEC.BAS' ([Text.Encoding]::ASCII.GetBytes("10 CLEAR 200,&HA000`r`n20 BLOAD `"AIRFRAME.BIN`"`r`n"))
    $out = AD install
    $d = Dump
    Check ((Text $d 'AUTOEXEC.BAK') -match 'AIRFRAME') 'install: 元の AUTOEXEC.BAS を BAK に残す'
    Check ((Text $d 'AUTOEXEC.BAS') -match 'RUN "AIRDESK.BAS"') 'install: AUTOEXEC.BAS がランチャー'
    $ab = FileBytes $d 'AIRDESK.BAS'
    Check ($ab[-1] -eq 0x1A -and $ab[-2] -eq 10 -and $ab[-3] -eq 13) 'install: AIRDESK.BAS は CRLF + 1Ah'
    $mb = FileBytes $d 'AIRDESK.BIN'
    Check ($mb -and $mb.Length -eq (Get-Item (Join-Path $root 'build\AIRDESK.BIN')).Length) 'install: メニュー本体 AIRDESK.BIN'
    Check (@($ab | Where-Object { $_ -ge 0xA6 -and $_ -le 0xDF }).Count -gt 0 -and [Text.Encoding]::GetEncoding(932).GetString($ab).Contains('ﾐﾂｶﾘﾏｾﾝ')) 'install: 半角カナが 1 バイトの MSX コード'
    Check ((Text $d 'AIRDESK.CAT') -eq "AIRDESK1`r`n`r`n3`r`nAIRPC,PCﾌｫﾙﾀﾞ`r`n") 'install: ランチャーにはファイラーだけ (待ち 3 秒)'

    # 2 回目の install は BAK を作り直さない
    $out = AD install
    Check ((Text (Dump) 'AUTOEXEC.BAK') -match 'AIRFRAME') 'install 2 回目: BAK はそのまま'

    # テスト用のアプリ
    New-Item -ItemType Directory (Join-Path $tmp 'proj\build') | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $tmp 'proj\build\TEST.BIN'), [byte[]](1..100))
    $ini = Join-Path $tmp 'test.ini'
    [IO.File]::WriteAllText($ini, "; test`r`nid=test1`r`ntitle=ﾃｽﾄ ｱﾌﾟﾘ, ﾜﾝ`r`ndir=proj`r`nfiles=build\TEST.BIN`r`nboot=CLEAR 200,&HA000:BLOAD`"TEST.BIN`",R`r`n", (New-Object Text.UTF8Encoding($false)))
    $ini2 = Join-Path $tmp 'test2.ini'
    [IO.File]::WriteAllText($ini2, "id=TEST2`r`ntitle=Second`r`nboot=PRINT `"HI`"`r`n", (New-Object Text.UTF8Encoding($false)))
    $out = AD add $ini $ini2
    $d = Dump
    Check ((FileBytes $d 'TEST.BIN').Length -eq 100) 'add: アプリのファイルを書き込む'
    Check ((Text $d 'TEST1.APP') -eq "10 CLEAR 200,&HA000:BLOAD`"TEST.BIN`",R`r`n20 ON ERROR GOTO 30:OPEN `"AIRDESK.MEM`" FOR INPUT AS #1:INPUT #1,H!:CLOSE #1:CLEAR 200,H!:RUN `"AIRDESK.BAS`"`r`n30 RUN `"AIRDESK.BAS`"`r`n" + [char]0x1A) 'add: 起動ファイル (戻るとランチャーに戻る)'
    Check ((Text $d 'AIRDESK.CAT') -eq "AIRDESK1`r`n`r`n3`r`nAIRPC,PCﾌｫﾙﾀﾞ`r`nTEST1,ﾃｽﾄ ｱﾌﾟﾘ, ﾜﾝ`r`nTEST2,Second`r`n") 'add: ランチャーに 2 つ並ぶ'

    # もう一度 add しても重複しない (最新版の書き直し)
    [IO.File]::WriteAllBytes((Join-Path $tmp 'proj\build\TEST.BIN'), [byte[]](1..120))
    $out = AD push $ini
    $d = Dump
    Check ((FileBytes $d 'TEST.BIN').Length -eq 120) 'push: 最新版で上書き'
    Check (([regex]::Matches((Text $d 'AIRDESK.CAT'), 'TEST1,')).Count -eq 1) 'push: ランチャーで重複しない'

    $out = AD auto test2 -Wait 5
    Check ((Text (Dump) 'AIRDESK.CAT') -match "^AIRDESK1`r`nTEST2`r`n5`r`n") 'auto: 自動起動と待ち秒数'
    $out = AD auto NOPE
    Check ($out -match 'ありません') 'auto: ランチャーにない ID はエラー'
    $out = AD list
    Check ($out -match '\* TEST2' -and $out -notmatch '起動ファイルがありません') 'list: 表示'

    $out = AD remove TEST2
    $d = Dump
    Check ((Text $d 'AIRDESK.CAT') -eq "AIRDESK1`r`n`r`n5`r`nAIRPC,PCﾌｫﾙﾀﾞ`r`nTEST1,ﾃｽﾄ ｱﾌﾟﾘ, ﾜﾝ`r`n") 'remove: ランチャーから外し、自動起動も解除'
    Check ($null -eq (FileBytes $d 'TEST2.APP')) 'remove: 起動ファイルを消す'

    # 全角のタイトルは断る
    [IO.File]::WriteAllText($ini2, "id=TEST3`r`ntitle=テスト`r`nboot=END`r`n", (New-Object Text.UTF8Encoding($false)))
    $out = AD add $ini2
    Check ($out -match '全角' -and $null -eq (FileBytes (Dump) 'TEST3.APP')) 'add: 全角タイトルは断る'

    # AUTOEXEC.BAS がほかのアプリに書き換えられたら list が知らせる
    Put 'AUTOEXEC.BAS' ([Text.Encoding]::ASCII.GetBytes("10 BLOAD `"AIRDECK.BIN`"`r`n"))
    $out = AD list
    Check ($out -match 'install で戻せます') 'list: AUTOEXEC.BAS の書き換えを知らせる'

    # 本物のアプリ定義 (各アプリがビルド済みのとき)
    $out = AD add (Join-Path $root 'apps\*.ini')
    $cat = Text (Dump) 'AIRDESK.CAT'
    Check ($cat -match 'AIRFRAME,' -and $cat -match 'AIRDECK,' -and $cat -match 'KEYCHK,' -and $cat -notmatch 'FDDLINK,' -and $null -ne (Text (Dump) 'FDDLINK.APP')) "add apps\*.ini: 本物のアプリ (FDD リンクは一覧に出さない) $(if ($cat -notmatch 'KEYCHK,') { $out })"

    # ---- FDD リンク (MSX 側は tests\fake-msx.ps1 がまねる)
    function New-Disk([int]$total, [int]$seed) {
        $d = New-Object byte[] ($total * 512); (New-Object Random $seed).NextBytes($d)
        $d[0x13] = $total -band 255; $d[0x14] = $total -shr 8; $d[0x15] = 0xF9; ,$d
    }
    function Start-FakeMsx([string]$fl, [switch]$Refuse, [switch]$Protect, [string]$Choices = '1 - 1 side|2 - 2 sides|') {
        $null = Invoke-WebRequest "http://localhost:$port/fat/files/FAKE.QUIT" -Method Delete -UseBasicParsing
        Start-Job -ScriptBlock { param($p, $s, $f, $r, $w, $c) & $s -Port $p -Floppy $f -Refuse:$r -Protect:$w -Choices $c } -ArgumentList $port, (Join-Path $PSScriptRoot 'fake-msx.ps1'), $fl, ([bool]$Refuse), ([bool]$Protect), $Choices
    }
    function Stop-FakeMsx($j) { Put 'FAKE.QUIT' ([byte[]](1)); Wait-Job $j -Timeout 10 | Out-Null; Remove-Job $j -Force }
    $floppy = Join-Path $tmp 'floppy.img'
    $dskPath = Join-Path $tmp 'game.dsk'
    $dsk = New-Disk 1440 11
    [IO.File]::WriteAllBytes($dskPath, $dsk)
    [IO.File]::WriteAllBytes($floppy, (New-Disk 1440 12))
    $fake = Start-FakeMsx $floppy
    Start-Sleep -Milliseconds 800
    $out = AD fdd-write $dskPath -PollMs 150
    Check ($out -match '書き込みました' -and ([IO.File]::ReadAllBytes($floppy) -join ',') -eq ($dsk -join ',')) "fdd-write: FDD が DSK と同じになる $(if ($out -notmatch '書き込みました') { $out })"
    Check ($out -match '確認してください') 'fdd-write: MSX での確認を知らせる'
    Check ($null -eq (FileBytes (Dump) 'DCPY.DAT')) 'fdd-write: 終わったら DCPY.DAT を消す'
    $readPath = Join-Path $tmp 'back.dsk'
    $out = AD fdd-read $readPath -PollMs 150
    Check ((Test-Path $readPath) -and ([IO.File]::ReadAllBytes($readPath) -join ',') -eq ($dsk -join ',')) "fdd-read: 吸い出した DSK が FDD と同じ $(if (-not (Test-Path $readPath)) { $out })"
    $out = AD fdd-read $readPath -PollMs 150
    Check ($out -match '-Force') 'fdd-read: 既にあるファイルは上書きしない'
    [IO.File]::WriteAllBytes($floppy, (New-Disk 720 13))
    $out = AD fdd-write $dskPath -PollMs 150
    Check ($out -match 'フォーマットが DSK と違います') 'fdd-write: フォーマット違いを伝える'
    Stop-FakeMsx $fake
    $fake = Start-FakeMsx $floppy -Refuse
    Start-Sleep -Milliseconds 800
    [IO.File]::WriteAllBytes($floppy, (New-Disk 1440 14))
    $out = AD fdd-write $dskPath -PollMs 150
    Check ($out -match 'MSX で中止しました') 'fdd-write: MSX で中止したとき'
    $out = AD fdd-format -PollMs 150
    Check ($out -match 'MSX で中止しました') 'fdd-format: MSX で中止したとき'
    Stop-FakeMsx $fake

    # ---- FDD のフォーマット
    $fake = Start-FakeMsx $floppy
    Start-Sleep -Milliseconds 800
    [IO.File]::WriteAllBytes($floppy, (New-Disk 720 15))
    $out = AD fdd-format -PollMs 150
    $fl = [IO.File]::ReadAllBytes($floppy)
    Check ($out -match 'フォーマットしました: 1440 セクタ' -and $fl.Length -eq 1440 * 512 -and $fl[0x15] -eq 0xF9) "fdd-format: -Choice なしなら 2DD $(if ($out -notmatch 'フォーマットしました') { $out })"
    Check ($out -match '2 - 2 sides' -and $out -match '確認してください') 'fdd-format: 種類を表示して MSX での確認を知らせる'
    $out = AD fdd-format -Choice 1 -PollMs 150
    Check ($out -match 'フォーマットしました: 720 セクタ' -and [IO.File]::ReadAllBytes($floppy).Length -eq 720 * 512) 'fdd-format -Choice 1: 1DD'
    $out = AD fdd-format -Choice 5 -PollMs 150
    Check ($out -match '選べません') 'fdd-format: 一覧にない番号は断る'
    Stop-FakeMsx $fake
    $fake = Start-FakeMsx $floppy -Protect
    Start-Sleep -Milliseconds 800
    $out = AD fdd-format -PollMs 150
    Check ($out -match '書き込み禁止') 'fdd-format: 書き込み禁止を伝える'
    Stop-FakeMsx $fake
    $fake = Start-FakeMsx $floppy -Choices '1 - Type A|2 - Type B|'
    Start-Sleep -Milliseconds 800
    $out = AD fdd-format -PollMs 150
    Check ($out -match '-Choice <番号>') 'fdd-format: 2DD がわからなければ番号を聞く'
    Stop-FakeMsx $fake
    [IO.File]::WriteAllBytes((Join-Path $tmp 'bad.dsk'), [byte[]](1..100))
    $out = AD fdd-write (Join-Path $tmp 'bad.dsk')
    Check ($out -match '512 バイト単位') 'fdd-write: 大きさがおかしい DSK は断る'
} finally {
    try { $null = Invoke-WebRequest "http://localhost:$port/__quit" -UseBasicParsing -TimeoutSec 2 } catch { }
    Stop-Job $mock -ErrorAction SilentlyContinue; Remove-Job $mock -Force -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

Write-Host '[Windows アプリの中身 (AirDeskCore.cs) とモックの ESERAMair]'
& $csc /nologo /codepage:65001 /optimize+ "/out:$root\build\CoreTest.exe" /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll "$root\app\AirDeskCore.cs" "$root\app\PcShare.cs" "$root\tests\CoreTest.cs"
if ($LASTEXITCODE -ne 0) { Check $false 'CoreTest.exe のビルド' }
else {
    $port2 = 18182
    $mock2 = Start-Job -ScriptBlock { param($p, $s) & $s -Port $p } -ArgumentList $port2, (Join-Path $PSScriptRoot 'mock-eseram.ps1')
    $floppy2 = Join-Path ([IO.Path]::GetTempPath()) ("airdesk-floppy-" + [guid]::NewGuid().ToString('N') + '.img')
    [IO.File]::WriteAllBytes($floppy2, (New-Object byte[] (1440 * 512)))
    try {
        $up = $false
        for ($i = 0; $i -lt 50 -and -not $up; $i++) {
            try { $null = Invoke-WebRequest "http://localhost:$port2/fat/status" -UseBasicParsing -TimeoutSec 2; $up = $true } catch { Start-Sleep -Milliseconds 200 }
        }
        $fake2 = Start-Job -ScriptBlock { param($p, $s, $f) & $s -Port $p -Floppy $f -Menu } -ArgumentList $port2, (Join-Path $PSScriptRoot 'fake-msx.ps1'), $floppy2
        Start-Sleep -Milliseconds 800
        & "$root\build\CoreTest.exe" $port2 $floppy2 "$root\src" "$root\build\FDDLINK.BIN"
        Check ($LASTEXITCODE -eq 0) 'AirDeskCore.cs のテスト'
    } finally {
        try { $null = Invoke-WebRequest "http://localhost:$port2/fat/files/FAKE.QUIT" -Method Post -Body ([byte[]](1)) -UseBasicParsing -TimeoutSec 2 } catch { }
        try { $null = Invoke-WebRequest "http://localhost:$port2/__quit" -UseBasicParsing -TimeoutSec 2 } catch { }
        foreach ($j in $fake2, $mock2) { if ($j) { Stop-Job $j -ErrorAction SilentlyContinue; Remove-Job $j -Force -ErrorAction SilentlyContinue } }
        Remove-Item $floppy2 -ErrorAction SilentlyContinue
    }
}

Write-Host '[FDDLINK.BIN を Z80 エミュレータで]'
& $csc /nologo /codepage:65001 /optimize+ "/out:$root\build\FddEmu.exe" "$root\tests\Z80.cs" "$root\tests\FddEmu.cs"
if ($LASTEXITCODE -ne 0) { Check $false 'FddEmu.exe のビルド' }
else {
    & "$root\build\FddEmu.exe" "$root\build\FDDLINK.BIN"
    Check ($LASTEXITCODE -eq 0) 'FDDLINK.BIN のエミュレータテスト'
    Write-Host '[airdeskq.inc (PC から終わらせる部品) を Z80 エミュレータで]'
    & "$root\tools\sjasmplus\sjasmplus.exe" --nologo --msg=war "--inc=$root\src" "$root\tests\aqtest.asm"
    if ($LASTEXITCODE -ne 0) { Check $false 'aqtest.asm のアセンブル' }
    else {
        & "$root\build\FddEmu.exe" "$root\build\AQTEST.BIN" aq
        Check ($LASTEXITCODE -eq 0) 'airdeskq.inc のエミュレータテスト'
    }
}

Write-Host '[AIRDESK.BIN (ランチャーのメニュー) を Z80 エミュレータで]'
& $csc /nologo /codepage:65001 /optimize+ "/out:$root\build\LaunchEmu.exe" /r:System.Drawing.dll "$root\tests\Z80.cs" "$root\tests\LaunchEmu.cs"
if ($LASTEXITCODE -ne 0) { Check $false 'LaunchEmu.exe のビルド' }
else {
    & "$root\build\LaunchEmu.exe" "$root\build\AIRDESK.BIN" "$root\build\airdesk.sym" "$root\build\emu"
    Check ($LASTEXITCODE -eq 0) 'AIRDESK.BIN のエミュレータテスト (画面は build\emu\*.png)'
}

if ($fail) { Write-Host "$fail 件失敗" -ForegroundColor Red; exit 1 }
Write-Host 'すべて成功' -ForegroundColor Green
