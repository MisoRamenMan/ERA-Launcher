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
    Put 'AIRPC.BAS' ([byte[]](65))      # 前の版の PCﾌｫﾙﾀﾞ
    Put 'AIRFS.CAC' ([byte[]](65))
    $out = AD install
    $d = Dump
    Check ((Text $d 'AUTOEXEC.BAK') -match 'AIRFRAME') 'install: 元の AUTOEXEC.BAS を BAK に残す'
    Check ((Text $d 'AUTOEXEC.BAS') -match 'RUN "AIRDESK.BAS"') 'install: AUTOEXEC.BAS がランチャー'
    $ab = FileBytes $d 'AIRDESK.BAS'
    Check ($ab[-1] -eq 0x1A -and $ab[-2] -eq 10 -and $ab[-3] -eq 13) 'install: AIRDESK.BAS は CRLF + 1Ah'
    $mb = FileBytes $d 'AIRDESK.BIN'
    Check ($mb -and $mb.Length -eq (Get-Item (Join-Path $root 'build\AIRDESK.BIN')).Length) 'install: メニュー本体 AIRDESK.BIN'
    Check (@($ab | Where-Object { $_ -ge 0xA6 -and $_ -le 0xDF }).Count -gt 0 -and [Text.Encoding]::GetEncoding(932).GetString($ab).Contains('ﾐﾂｶﾘﾏｾﾝ')) 'install: 半角カナが 1 バイトの MSX コード'
    Check ((Text $d 'AIRDESK.CAT') -eq "AIRDESK1`r`n`r`n0`r`n") 'install: ランチャーは空 (自動起動の行は空と 0)'
    Check ($null -eq (FileBytes $d 'AIRPC.BAS') -and $null -eq (FileBytes $d 'AIRFS.CAC')) 'install: 前の版の PCﾌｫﾙﾀﾞ のファイルを消す'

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
    Check ((Text $d 'AIRDESK.CAT') -eq "AIRDESK1`r`n`r`n0`r`nTEST1,ﾃｽﾄ ｱﾌﾟﾘ, ﾜﾝ`r`nTEST2,Second`r`n") 'add: ランチャーに 2 つ並ぶ'

    # もう一度 add しても重複しない (最新版の書き直し)
    [IO.File]::WriteAllBytes((Join-Path $tmp 'proj\build\TEST.BIN'), [byte[]](1..120))
    $out = AD push $ini
    $d = Dump
    Check ((FileBytes $d 'TEST.BIN').Length -eq 120) 'push: 最新版で上書き'
    Check (([regex]::Matches((Text $d 'AIRDESK.CAT'), 'TEST1,')).Count -eq 1) 'push: ランチャーで重複しない'

    $out = AD auto test2
    Check ($out -match '知らないコマンド') 'auto: 自動起動はやめた (知らないコマンド)'
    # ERALauncher.exe で SD カードに置いたアプリ (場所の欄) と、前の版の自動起動の行
    $c0 = Text (Dump) 'AIRDESK.CAT'
    Put 'AIRDESK.CAT' ([Text.Encoding]::GetEncoding(932).GetBytes($c0.Replace("AIRDESK1`r`n`r`n0`r`n", "AIRDESK1`r`nTEST2`r`n5`r`n").TrimEnd([char]0x1A) + "GARDEN,Garden,SB:\APPS\GARDEN`r`n"))
    $out = AD list
    Check ($out -match 'A: TEST2' -and $out -match 'SD GARDEN +Garden +\(B:\\APPS\\GARDEN\)' -and $out -notmatch '自動起動' -and $out -match '起動ファイルがありません') "list: 表示 (場所つき) $out"

    $out = AD remove TEST2
    $d = Dump
    Check ((Text $d 'AIRDESK.CAT') -eq "AIRDESK1`r`n`r`n0`r`nTEST1,ﾃｽﾄ ｱﾌﾟﾘ, ﾜﾝ`r`nGARDEN,Garden,SB:\APPS\GARDEN`r`n") 'remove: ランチャーから外す (SD カードのアプリの場所の欄は残す)'
    Check ($null -eq (FileBytes $d 'TEST2.APP')) 'remove: 起動ファイルを消す'
    [IO.File]::WriteAllText($ini2, "id=GARDEN`r`ntitle=Garden`r`nboot=END`r`n", (New-Object Text.UTF8Encoding($false)))
    $out = AD add $ini2
    Check ($out -match 'SD カードに置いたアプリ' -and $null -eq (FileBytes (Dump) 'GARDEN.APP')) 'add: SD カードに置いたアプリは断る (ESERAMair に戻ってしまうため)'
    Put 'AIRDESK.CAT' ([Text.Encoding]::GetEncoding(932).GetBytes((Text (Dump) 'AIRDESK.CAT').Replace("GARDEN,Garden,SB:\APPS\GARDEN`r`n", "")))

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
    Check ($cat -match 'AIRFRAME,' -and $cat -match 'AIRDECK,' -and $cat -match 'KEYCHK,' ) "add apps\*.ini: 本物のアプリ $(if ($cat -notmatch 'KEYCHK,') { $out })"

} finally {
    try { $null = Invoke-WebRequest "http://localhost:$port/__quit" -UseBasicParsing -TimeoutSec 2 } catch { }
    Stop-Job $mock -ErrorAction SilentlyContinue; Remove-Job $mock -Force -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

Write-Host '[Windows アプリの中身 (AirDeskCore.cs) とモックの ESERAMair]'
& $csc /nologo /codepage:65001 /optimize+ "/out:$root\build\CoreTest.exe" /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll "$root\app\AirDeskCore.cs" "$root\tests\CoreTest.cs"
if ($LASTEXITCODE -ne 0) { Check $false 'CoreTest.exe のビルド' }
else {
    $port2 = 18182
    $mock2 = Start-Job -ScriptBlock { param($p, $s) & $s -Port $p } -ArgumentList $port2, (Join-Path $PSScriptRoot 'mock-eseram.ps1')
    try {
        $up = $false
        for ($i = 0; $i -lt 50 -and -not $up; $i++) {
            try { $null = Invoke-WebRequest "http://localhost:$port2/fat/status" -UseBasicParsing -TimeoutSec 2; $up = $true } catch { Start-Sleep -Milliseconds 200 }
        }
        $fake2 = Start-Job -ScriptBlock { param($p, $s) & $s -Port $p } -ArgumentList $port2, (Join-Path $PSScriptRoot 'fake-msx.ps1')
        Start-Sleep -Milliseconds 800
        & "$root\build\CoreTest.exe" $port2 "$root\src"
        Check ($LASTEXITCODE -eq 0) 'AirDeskCore.cs のテスト'
    } finally {
        try { $null = Invoke-WebRequest "http://localhost:$port2/fat/files/FAKE.QUIT" -Method Post -Body ([byte[]](1)) -UseBasicParsing -TimeoutSec 2 } catch { }
        try { $null = Invoke-WebRequest "http://localhost:$port2/__quit" -UseBasicParsing -TimeoutSec 2 } catch { }
        foreach ($j in $fake2, $mock2) { if ($j) { Stop-Job $j -ErrorAction SilentlyContinue; Remove-Job $j -Force -ErrorAction SilentlyContinue } }
    }
}

Write-Host '[並べ替えの画面 (MainForm) と偽の ESERAMair]'
& $csc /nologo /codepage:65001 /optimize+ /main:OrderUiTest "/out:$root\build\OrderUiTest.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll "/resource:$root\src\AIRDESK.BAS,AIRDESK.BAS" "/resource:$root\src\AUTOEXEC.BAS,AUTOEXEC.BAS" "/resource:$root\build\AIRDESK.BIN,AIRDESK.BIN" "/resource:$root\build\SDLINK.BIN,SDLINK.BIN" "$root\app\MainForm.cs" "$root\app\BackupUi.cs" "$root\app\AirDeskCore.cs" "$root\app\EseramBackup.cs" "$root\tests\OrderUiTest.cs"
if ($LASTEXITCODE -ne 0) { Check $false 'OrderUiTest.exe のビルド' }
else {
    $port3 = 18183
    $mock3 = Start-Job -ScriptBlock { param($p, $s) & $s -Port $p } -ArgumentList $port3, (Join-Path $PSScriptRoot 'mock-eseram.ps1')
    try {
        $up = $false
        for ($i = 0; $i -lt 50 -and -not $up; $i++) {
            try { $null = Invoke-WebRequest "http://localhost:$port3/fat/status" -UseBasicParsing -TimeoutSec 2; $up = $true } catch { Start-Sleep -Milliseconds 200 }
        }
        & "$root\build\OrderUiTest.exe" $port3 "$root\build"
        Check ($LASTEXITCODE -eq 0) '並べ替えの画面のテスト'
    } finally {
        try { $null = Invoke-WebRequest "http://localhost:$port3/__quit" -UseBasicParsing -TimeoutSec 2 } catch { }
        Stop-Job $mock3 -ErrorAction SilentlyContinue; Remove-Job $mock3 -Force -ErrorAction SilentlyContinue
    }
}
Write-Host '[丸ごとバックアップと復元 (EseramBackup.cs) と偽の ESERAMair]'
& $csc /nologo /codepage:65001 /optimize+ "/out:$root\build\BackupTest.exe" /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll "$root\app\AirDeskCore.cs" "$root\app\EseramBackup.cs" "$root\tests\BackupTest.cs"
if ($LASTEXITCODE -ne 0) { Check $false 'BackupTest.exe のビルド' }
else {
    & "$root\build\BackupTest.exe"
    Check ($LASTEXITCODE -eq 0) 'EseramBackup.cs のテスト'
}

Write-Host '[airdeskq.inc (PC から終わらせる部品) を Z80 エミュレータで]'
& $csc /nologo /codepage:65001 /optimize+ "/out:$root\build\AqEmu.exe" "$root\tests\Z80.cs" "$root\tests\AqEmu.cs"
if ($LASTEXITCODE -ne 0) { Check $false 'AqEmu.exe のビルド' }
else {
    & "$root\tools\sjasmplus\sjasmplus.exe" --nologo --msg=war "--inc=$root\src" "$root\tests\aqtest.asm"
    if ($LASTEXITCODE -ne 0) { Check $false 'aqtest.asm のアセンブル' }
    else {
        & "$root\build\AqEmu.exe" "$root\build\AQTEST.BIN"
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

Write-Host '[SDLINK.BIN (SD カードを PC から読み書きする MSX 側) を Z80 エミュレータで]'
& $csc /nologo /codepage:65001 /optimize+ "/out:$root\build\SdEmu.exe" /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll "$root\tests\Z80.cs" "$root\tests\SdEmu.cs" "$root\app\AirDeskCore.cs"
if ($LASTEXITCODE -ne 0) { Check $false 'SdEmu.exe のビルド' }
else {
    & "$root\build\SdEmu.exe" "$root\build\SDLINK.BIN" "$root\build\sdlink.sym"
    Check ($LASTEXITCODE -eq 0) 'SDLINK.BIN のエミュレータテスト'
}
if ($fail) { Write-Host "$fail 件失敗" -ForegroundColor Red; exit 1 }
Write-Host 'すべて成功' -ForegroundColor Green
