<#
  ERA Launcher (仮) — ESERAMair のランチャーと自動起動を PC から操作する

  使い方:
    .\airdesk.ps1 install                 AUTOEXEC.BAS をランチャーにする (一度だけ)
    .\airdesk.ps1 add apps\airframe.ini   アプリを登録・最新版を書き込む (何度でも。複数指定可)
    .\airdesk.ps1 auto AIRFRAME [-Wait 3] 電源 ON で自動起動するアプリ (off で自動起動しない)
    .\airdesk.ps1 remove AIRFRAME         ランチャーから外す (アプリのファイルは残す)
    .\airdesk.ps1 list                    ランチャーの中身を表示
    .\airdesk.ps1 fdd-write game.dsk      DSK イメージを MSX の実 FDD に書き込む
    .\airdesk.ps1 fdd-read  backup.dsk    MSX の実 FDD を DSK イメージに吸い出す
    .\airdesk.ps1 fdd-format [-Choice 2]  MSX の実 FDD をフォーマットする (-Choice なしなら 2DD を選ぶ)
                                          (どれも MSX でランチャーの「FDD ﾘﾝｸ」を起動しておく)

  共通: -HostName (既定 eseram.local。環境変数 AIRDESK_HOST でも指定可) -Port (既定 8080)

  注意: MSX がディスクを読んでいる最中に書き込むと ESERAMair の Pico が止まることがある。
        書き込むときは MSX をランチャーのメニュー画面か BASIC の Ok で止めておくこと。
#>
param(
    [Parameter(Position = 0)][string]$Command = 'list',
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)][string[]]$Items,
    [string]$HostName = $(if ($env:AIRDESK_HOST) { $env:AIRDESK_HOST } else { 'eseram.local' }),
    [int]$Port = 8080,
    [int]$Wait = -1,
    [switch]$Force,
    [int]$Choice = 0,            # fdd-format: フォーマットの種類の番号 (0 = 自動で 2DD)
    [int]$PollMs = 2000          # FDD リンク: MSX の返事を見る間隔
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
[Net.ServicePointManager]::Expect100Continue = $false
$base = "http://${HostName}:$Port"
$catName = 'AIRDESK.CAT'
$catMagic = 'AIRDESK1'
# ---- ESERAMair REST API ----
# 大きなファイルを書いた直後などは 503 (忙しい) が返るので、少し待ってやり直す
# ESERAMair の Wi-Fi は不安定なときがあり、つながらない・途中で切れる (届いた中身が Content-Length より短い) ことがある。
# どちらも少し待ってやり直す (切れた中身を正しいファイルとして扱わないため)。
function Invoke-Eseram([string]$Method, [string]$UrlPath, [byte[]]$Body) {
    $busy = 0; $broken = 0
    while ($true) {
        $r = Invoke-EseramOnce $Method $UrlPath $Body
        if ($r.Broken) {
            $broken++
            if ($broken -ge $(if ($r.NoResponse) { 3 } else { 5 })) {
                if ($r.NoResponse) { throw "$($r.Broken)`n続くときは Pico が止まっているかもしれないので、MSX の電源を入れ直してください。" }
                throw "$($r.Broken)`n$broken 回やり直しても同じでした。ESERAMair の Wi-Fi が不安定です (ルーターとの距離や電波の混雑を確かめてください)。"
            }
            Start-Sleep -Milliseconds 1500
            continue
        }
        if ($r.Status -ne 503 -or $busy -ge 30) { return $r }
        $busy++
        Start-Sleep -Milliseconds 1000
    }
}
function Invoke-EseramOnce([string]$Method, [string]$UrlPath, [byte[]]$Body) {
    $req = [Net.HttpWebRequest]::Create($base + $UrlPath)
    $req.Method = $Method
    $req.Timeout = 20000
    $req.ReadWriteTimeout = 20000
    $req.KeepAlive = $false          # 同時に 1 リクエストしか受け付けないため
    try {
        if ($null -ne $Body) {
            $req.ContentType = 'application/octet-stream'
            $req.ContentLength = $Body.Length
            $s = $req.GetRequestStream(); $s.Write($Body, 0, $Body.Length); $s.Close()
        } elseif ($Method -ne 'GET') { $req.ContentLength = 0 }
        $res = $req.GetResponse()
    }
    catch {
        $ex = $_.Exception
        while ($ex -and -not ($ex -is [Net.WebException])) { $ex = $ex.InnerException }
        if ($ex -and $ex.Response) { $res = $ex.Response }
        else { return [pscustomobject]@{ Broken = "ESERAMair ($base) が応答しません: $($_.Exception.Message)"; NoResponse = $true } }
    }
    $want = $res.ContentLength       # 分からない (chunked) ときは -1
    $ms = New-Object IO.MemoryStream
    try { $res.GetResponseStream().CopyTo($ms) }
    catch { $res.Close(); return [pscustomobject]@{ Broken = "$Method $UrlPath の応答が途中で切れました ($($ms.Length) / $want バイト)"; NoResponse = $false } }
    $res.Close()
    if ($want -ge 0 -and $ms.Length -ne $want) {
        return [pscustomobject]@{ Broken = "$Method $UrlPath の応答が途中で切れました ($($ms.Length) / $want バイト)"; NoResponse = $false }
    }
    [pscustomobject]@{ Status = [int]$res.StatusCode; Bytes = $ms.ToArray(); Broken = $null; NoResponse = $false }
}
function Get-EseramFile([string]$Name) {
    $r = Invoke-Eseram 'GET' "/fat/files/$Name" $null
    if ($r.Status -eq 200) { return ,$r.Bytes }
    if ($r.Status -eq 404) { return $null }
    throw "$Name を読めませんでした (HTTP $($r.Status))"
}
function Send-EseramFile([string]$Name, [byte[]]$Data, [switch]$Quiet) {
    $r = Invoke-Eseram 'POST' "/fat/files/$Name" $Data
    if ($r.Status -lt 200 -or $r.Status -ge 300) { throw "$Name の書き込みに失敗しました (HTTP $($r.Status)): $([Text.Encoding]::UTF8.GetString($r.Bytes))" }
    if (-not $Quiet) { Write-Host "  書き込みました: $Name ($($Data.Length) バイト)" }
}
function Remove-EseramFile([string]$Name) { [void](Invoke-Eseram 'DELETE' "/fat/files/$Name" $null) }
function Get-EseramStatus {
    $r = Invoke-Eseram 'GET' '/fat/status' $null
    if ($r.Status -ne 200) { throw "ESERAMair の状態を読めませんでした (HTTP $($r.Status))" }
    [Text.Encoding]::UTF8.GetString($r.Bytes) | ConvertFrom-Json
}
function Get-EseramSize([string]$Name) {
    $r = Invoke-Eseram 'GET' "/fat/files/$Name`?stat=true" $null
    if ($r.Status -ne 200) { return 0 }
    [long](([Text.Encoding]::UTF8.GetString($r.Bytes) | ConvertFrom-Json).size)
}

# ---- MSX の文字コード (半角カナは Shift_JIS の 1 バイト文字と同じ) ----
$sjis = [Text.Encoding]::GetEncoding(932, (New-Object Text.EncoderExceptionFallback), (New-Object Text.DecoderReplacementFallback('?')))
function ConvertTo-MsxBytes([string]$Text, [string]$What) {
    try { $b = $sjis.GetBytes($Text) } catch { throw "$What に MSX で表示できない文字があります: $Text" }
    if ($b.Length -ne $Text.Length) { throw "$What に全角文字があります (半角英数・半角カナだけにしてください): $Text" }
    ,$b
}
# BASIC のテキストを MSX 用の ASCII セーブ形式 (CRLF + 末尾 1Ah) にする
function ConvertTo-MsxBasic([string]$Text, [string]$What) {
    $lines = @($Text -split "`r?`n" | Where-Object { $_.Trim() -ne '' })
    foreach ($l in $lines) { if ($l.Length -gt 250) { throw "$What の行が長すぎます: $l" } }
    $b = ConvertTo-MsxBytes (($lines -join "`r`n") + "`r`n") $What
    ,([byte[]]($b + [byte]0x1A))
}

# ---- ランチャー (AIRDESK.CAT) ----
#  1 行目 AIRDESK1 / 2 行目 自動起動するアプリの ID (空 = しない) / 3 行目 待ち秒数 / 4 行目から "ID,タイトル"
function Read-Catalog {
    $b = Get-EseramFile $catName
    if ($null -eq $b) { return $null }
    $t = $sjis.GetString([byte[]]@($b | Where-Object { $_ -ne 0x1A }))
    $lines = @($t -split "`r?`n")
    if ($lines.Count -lt 3 -or $lines[0] -ne $catMagic) { throw "$catName の形式が違います" }
    $apps = New-Object Collections.ArrayList
    foreach ($l in $lines[3..($lines.Count)]) {
        if (-not $l) { continue }
        $p = $l.IndexOf(',')
        if ($p -gt 0) { [void]$apps.Add([pscustomobject]@{ Id = $l.Substring(0, $p); Title = $l.Substring($p + 1) }) }
    }
    [pscustomobject]@{ Auto = $lines[1].Trim(); Wait = [int]("0" + $lines[2].Trim()); Apps = $apps }
}
function Write-Catalog($Cat) {
    $lines = @($catMagic, $Cat.Auto, [string]$Cat.Wait) + @($Cat.Apps | ForEach-Object { "$($_.Id),$($_.Title)" })
    Send-EseramFile $catName (ConvertTo-MsxBytes (($lines -join "`r`n") + "`r`n") $catName)
}
function Get-InstalledCatalog {
    $c = Read-Catalog
    if ($null -eq $c) { throw "ランチャーがまだありません。先に .\airdesk.ps1 install を実行してください" }
    $c
}

# ---- アプリ定義 (.ini) ----
function Read-AppIni([string]$Path) {
    if (-not (Test-Path $Path)) { throw "$Path がありません" }
    $full = (Resolve-Path $Path).Path
    $d = @{}
    foreach ($l in [IO.File]::ReadAllLines($full, [Text.Encoding]::UTF8)) {
        $t = $l.Trim()
        if ($t -eq '' -or $t.StartsWith(';') -or $t.StartsWith('#')) { continue }
        $p = $t.IndexOf('=')
        if ($p -gt 0) { $d[$t.Substring(0, $p).Trim().ToLower()] = $t.Substring($p + 1).Trim() }
    }
    foreach ($k in 'id', 'title', 'boot') { if (-not $d[$k]) { throw "$Path に $k= がありません" } }
    $id = $d['id'].ToUpper()
    if ($id -notmatch '^[A-Z0-9_]{1,8}$') { throw "$Path の id は半角英数字 8 文字以内にしてください: $id" }
    if ($id -in 'AIRDESK', 'AUTOEXEC') { throw "$Path の id に $id は使えません" }
    [void](ConvertTo-MsxBytes $d['title'] "$Path の title")
    if ($d['title'].Length -gt 31) { Write-Warning "$Path の title は 31 文字までしか表示されません" }
    $dir = Split-Path -Parent $full
    if ($d['dir']) { $dir = [IO.Path]::GetFullPath((Join-Path $dir $d['dir'])) }
    $files = @()
    if ($d['files']) {
        foreach ($f in ($d['files'] -split ',')) {
            $f = $f.Trim(); if (-not $f) { continue }
            $fp = Join-Path $dir $f
            if (-not (Test-Path $fp)) { throw "$fp がありません (先にそのアプリをビルドしてください)" }
            $n = [IO.Path]::GetFileName($fp).ToUpper()
            if ($n -notmatch '^[A-Z0-9_\-]{1,8}(\.[A-Z0-9_\-]{1,3})?$') { throw "MSX のファイル名 (8 文字 + 拡張子 3 文字) にしてください: $n" }
            if ($n -in 'AUTOEXEC.BAS', 'AIRDESK.BAS', 'AIRDESK.BIN', 'AIRDESK.MEM', 'AIRDESK.REQ', 'AIRDESK.STS', 'AIRPC.BAS', 'AIRRUN.BAS', 'AIRFS.REQ', 'AIRFS.STS', 'AIRFS.LST', 'AIRFS.CAC', $catName, "$id.APP") { throw "$n は ERA Launcher が使う名前なので書き込めません" }
            $files += [pscustomobject]@{ Name = $n; Path = $fp }
        }
    }
    [pscustomobject]@{ Id = $id; Title = $d['title']; Boot = $d['boot']; Files = $files; Ini = $full; Hidden = ($d['hidden'] -eq '1') }
}
# 起動用の小さな BASIC: アプリを起動し、BASIC に戻ってきたらランチャーに戻る
#  戻るときは、アプリが CLEAR で下げたメモリの上限を、電源 ON のときの値 (AUTOEXEC.BAS が AIRDESK.MEM に書いておく) に戻してからランチャーを読む
$returnLine = "20 ON ERROR GOTO 30:OPEN `"AIRDESK.MEM`" FOR INPUT AS #1:INPUT #1,H!:CLOSE #1:CLEAR 200,H!:RUN `"AIRDESK.BAS`"`n30 RUN `"AIRDESK.BAS`""
# 古い戻り方 (20 RUN "AIRDESK.BAS" や、前の版の F349 を使う CLEAR)
$oldReturn = '(?m)^20 (CLEAR 200,PEEK\(&HF349\)\+PEEK\(&HF34A\)\*256:)?RUN ?"AIRDESK\.BAS"(?=\r?$)'
function New-Launcher($App) {
    ConvertTo-MsxBasic "10 $($App.Boot)`n$returnLine" "$($App.Ini) の boot"
}

# ---- AUTOEXEC.BAS ----
function Test-OurAutoexec([byte[]]$b) { $null -ne $b -and [Text.Encoding]::ASCII.GetString($b) -match 'AIRDESK' }
function Get-AutoexecHint([byte[]]$b) {
    $t = [Text.Encoding]::ASCII.GetString($b)
    if ($t -match 'AIRDECK\.BIN') { return 'AirDeck (apps\airdeck.ini でランチャーに登録できます)' }
    if ($t -match 'AIRFRAME\.BIN') { return 'AirFrame (apps\airframe.ini でランチャーに登録できます)' }
    if ($t -match 'KEYCHK\.BIN') { return 'KEYチェッカー (apps\keychk.ini でランチャーに登録できます)' }
    'ほかのプログラム'
}
function Read-SourceBasic([string]$Name) { [IO.File]::ReadAllText((Join-Path $root "src\$Name"), [Text.Encoding]::UTF8) }

function Write-Caution { Write-Host "MSX はランチャーのメニュー画面か BASIC の Ok で止めておいてください (ディスク読み込み中に書き込むと ESERAMair が止まることがあります)。" -ForegroundColor Yellow }

# ---- FDD リンク (MSX 側は FDDLINK.BIN) ----
#  PC -> MSX: DCPY.REQ "FDDLINK <seq> INFO | WRITE <k> <first> <count> <total> | READ <k> <first> <count> | FORMAT <n>"
#  MSX -> PC: DCPY.STS "FDDLINK <seq> DONE | INFO <total> <media> | CHOICES <選択肢 (改行は |)> | BUSY CONFIRM | ABORT | ERR <理由> ..."
#  DSK は DCPY.DAT で 288 セクタ (144KB) ずつやり取りする (ESERAMair の空きに 720KB を置かなくて済むように)
$chunkSec = 288
function Get-NextSeq {
    $b = Get-EseramFile 'DCPY.REQ'
    if ($null -ne $b -and [Text.Encoding]::ASCII.GetString($b) -match '^FDDLINK (\d+)') { return ([int]$Matches[1] % 30000) + 1 }
    1
}
# 依頼を書いて、同じ番号の返事が来るまで待つ。返事 (DONE などの部分) を返す
function Invoke-FddLink([int]$Seq, [string]$Request, [int]$FirstTimeoutSec, [int]$TimeoutSec) {
    Send-EseramFile 'DCPY.REQ' ([Text.Encoding]::ASCII.GetBytes("FDDLINK $Seq $Request`r`n")) -Quiet
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $heard = $false; $told = $false
    while ($true) {
        Start-Sleep -Milliseconds $PollMs
        $b = Get-EseramFile 'DCPY.STS'
        if ($null -ne $b -and $sjis.GetString($b) -match "^FDDLINK $Seq (.*?)\s*$") {
            $r = $Matches[1]
            if ($r -eq 'BUSY CONFIRM') {
                if (-not $told) { Write-Host '  MSX の画面で確認してください (RET で実行 / ESC で中止)' -ForegroundColor Yellow; $told = $true }
                $heard = $true; continue          # 確認を待つ (時間切れにしない)
            }
            return $r
        }
        $limit = if ($heard) { $TimeoutSec } else { $FirstTimeoutSec }
        if ($sw.Elapsed.TotalSeconds -gt $limit) {
            if ($heard) { throw "MSX から返事がありません ($limit 秒)。MSX の画面を確かめてください" }
            throw "MSX が応答しません。MSX でランチャーの「FDD ﾘﾝｸ」を起動してから、もう一度実行してください"
        }
    }
}
function Get-FddError([string]$r, [int]$DskSectors) {
    $w = $r -split ' '
    switch ($w[1]) {
        'FORMAT' { "FDD のフォーマットが DSK と違います (FDD は $($w[2]) セクタ、DSK は $DskSectors セクタ)。FDD を DSK と同じ形式 (720KB の DSK なら 2DD) でフォーマットしてください (.\airdesk.ps1 fdd-format でできます)" }
        'FMTFAIL' {
            $why = switch ([int]$w[2]) {
                { $_ -in 0, 248 } { '書き込み禁止になっています' }
                { $_ -in 2, 252 } { 'ディスクが入っていません' }
                default { "エラーの種類 $($w[2])" }
            }
            "フォーマットできませんでした ($why)"
        }
        'CHOICE' { 'フォーマットの種類の番号が違います (-Choice は 1〜9)' }
        'READ' { "FDD のセクタ $($w[2]) 付近を読めませんでした (ディスクが入っていない・フォーマットされていない・傷んでいる)" }
        'WRITE' { "FDD のセクタ $($w[2]) 付近に書き込めませんでした (書き込み禁止になっていないか、ディスクが傷んでいないか確かめてください)" }
        'NODATA' { 'MSX が DCPY.DAT を見つけられませんでした' }
        'SHORT' { 'DCPY.DAT が途中で切れていました' }
        'CREATE' { 'MSX が ESERAMair に DCPY.DAT を作れませんでした' }
        'FULL' { 'ESERAMair の空きが足りず、MSX が DCPY.DAT を書けませんでした' }
        'COMMAND' { 'MSX 側の FDDLINK.BIN が古いようです (.\airdesk.ps1 add apps\fddlink.ini で入れ直してください)' }
        default { "MSX でエラー: $r" }
    }
}
function Test-ChunkSpace {
    $free = [long](Get-EseramStatus).free_size + (Get-EseramSize 'DCPY.DAT')
    $need = $chunkSec * 512 + 32KB
    if ($free -lt $need) { throw "ESERAMair の空きが足りません (必要 $([int]($need / 1KB))KB / 空き $([int]($free / 1KB))KB)。不要なファイルを消してください" }
}

switch ($Command.ToLower()) {
    'fdd-write' {
        if (-not $Items) { throw '書き込む DSK ファイルを指定してください (例: .\airdesk.ps1 fdd-write game.dsk)' }
        $dsk = [IO.File]::ReadAllBytes((Resolve-Path $Items[0]).Path)
        if ($dsk.Length -eq 0 -or $dsk.Length % 512 -ne 0) { throw "DSK の大きさが 512 バイト単位ではありません ($($dsk.Length) バイト)" }
        $total = $dsk.Length / 512
        $bpb = [BitConverter]::ToUInt16($dsk, 0x13)
        if ($bpb -ne $total) { Write-Warning "DSK の中の総セクタ数 ($bpb) とファイルの大きさ ($total セクタ) が違います。ファイルの大きさで書き込みます" }
        Write-Host ("{0}: {1} セクタ ({2}KB) を FDD に書き込みます" -f [IO.Path]::GetFileName($Items[0]), $total, ($total / 2))
        Test-ChunkSpace
        $seq = Get-NextSeq
        $sw = [Diagnostics.Stopwatch]::StartNew()
        try {
            for ($k = 0; $k * $chunkSec -lt $total; $k++) {
                $first = $k * $chunkSec
                $count = [Math]::Min($chunkSec, $total - $first)
                $part = New-Object byte[] ($count * 512)
                [Array]::Copy($dsk, $first * 512, $part, 0, $part.Length)
                Send-EseramFile 'DCPY.DAT' $part -Quiet
                $r = Invoke-FddLink $seq "WRITE $k $first $count $total" 20 300
                if ($r -eq 'ABORT') { throw 'MSX で中止しました' }
                if ($r -ne 'DONE') { throw (Get-FddError $r $total) }
                Write-Host ("  {0,4} / {1} セクタ" -f ($first + $count), $total)
                $seq = ($seq % 30000) + 1
            }
        } finally { Remove-EseramFile 'DCPY.DAT' }
        Write-Host ("書き込みました ({0:0} 秒)。" -f $sw.Elapsed.TotalSeconds) -ForegroundColor Green
    }
    'fdd-read' {
        if (-not $Items) { throw '保存する DSK ファイル名を指定してください (例: .\airdesk.ps1 fdd-read backup.dsk)' }
        $out = if ([IO.Path]::IsPathRooted($Items[0])) { $Items[0] } else { [IO.Path]::GetFullPath((Join-Path (Get-Location) $Items[0])) }
        if ((Test-Path $out) -and -not $Force) { throw "$out はもうあります。上書きするなら -Force を付けてください" }
        $seq = Get-NextSeq
        $r = Invoke-FddLink $seq 'INFO' 20 60
        if ($r -notmatch '^INFO (\d+) (\d+)$') { throw (Get-FddError $r 0) }
        $total = [int]$Matches[1]
        if ($total -le 0 -or $total -gt 65535) { throw "FDD の総セクタ数がおかしいです ($total)" }
        Write-Host ("FDD: {0} セクタ ({1}KB、メディア ID {2:X2}h) を吸い出します" -f $total, ($total / 2), [int]$Matches[2])
        Test-ChunkSpace
        $all = New-Object IO.MemoryStream
        $sw = [Diagnostics.Stopwatch]::StartNew()
        try {
            for ($k = 0; $k * $chunkSec -lt $total; $k++) {
                $seq = ($seq % 30000) + 1
                $first = $k * $chunkSec
                $count = [Math]::Min($chunkSec, $total - $first)
                $r = Invoke-FddLink $seq "READ $k $first $count" 20 300
                if ($r -eq 'ABORT') { throw 'MSX で中止しました' }
                if ($r -ne 'DONE') { throw (Get-FddError $r $total) }
                $part = Get-EseramFile 'DCPY.DAT'
                if ($null -eq $part -or $part.Length -ne $count * 512) { throw "DCPY.DAT の大きさが違います ($(if ($part) { $part.Length } else { 0 }) バイト、$($count * 512) バイトのはず)" }
                $all.Write($part, 0, $part.Length)
                Write-Host ("  {0,4} / {1} セクタ" -f ($first + $count), $total)
            }
        } finally { Remove-EseramFile 'DCPY.DAT' }
        [IO.File]::WriteAllBytes($out, $all.ToArray())
        Write-Host ("{0} に保存しました ({1} バイト、{2:0} 秒)。" -f $out, $all.Length, $sw.Elapsed.TotalSeconds) -ForegroundColor Green
    }
    'fdd-format' {
        $seq = Get-NextSeq
        $r = Invoke-FddLink $seq 'FORMAT 0' 20 60
        if ($r -notmatch '^CHOICES ?(.*)$') { throw (Get-FddError $r 0) }
        $choices = @($Matches[1] -split '\|' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        if ($choices.Count -gt 0) {
            Write-Host 'FDD のフォーマットの種類:'
            foreach ($c in $choices) { Write-Host "  $c" }
        }
        $sel = $Choice
        if ($sel -eq 0) {
            if ($choices.Count -le 1) { $sel = 1 }
            else {
                $hit = @($choices | Where-Object { $_ -match '(?i)double|2dd|720|2 ?sides?' })
                if ($hit.Count -eq 1 -and $hit[0] -match '^(\d)') { $sel = [int]$Matches[1] }
                else { throw 'どの種類でフォーマットするか、-Choice <番号> で指定してください (例: .\airdesk.ps1 fdd-format -Choice 2)' }
            }
        }
        if ($sel -lt 1 -or $sel -gt 9) { throw '-Choice は 1〜9 にしてください' }
        if ($choices.Count -gt 1 -and -not ($choices | Where-Object { $_ -match "^$sel\D" })) { throw "-Choice $sel は選べません (上の一覧の番号にしてください)" }
        $label = @($choices | Where-Object { $_ -match "^$sel\D" })
        Write-Host ("FDD を {0} でフォーマットします" -f $(if ($label) { "「$($label[0])」" } else { "$sel 番" }))
        $seq = ($seq % 30000) + 1
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $r = Invoke-FddLink $seq "FORMAT $sel" 20 300
        if ($r -eq 'ABORT') { throw 'MSX で中止しました' }
        if ($r -ne 'DONE') { throw (Get-FddError $r 0) }
        $seq = ($seq % 30000) + 1
        $r = Invoke-FddLink $seq 'INFO' 20 60
        if ($r -match '^INFO (\d+) (\d+)$') {
            Write-Host ("フォーマットしました: {0} セクタ ({1}KB、メディア ID {2:X2}h、{3:0} 秒)。" -f [int]$Matches[1], ([int]$Matches[1] / 2), [int]$Matches[2], $sw.Elapsed.TotalSeconds) -ForegroundColor Green
        } else { Write-Warning ("フォーマットは終わりましたが、確かめのための読み込みに失敗しました: " + (Get-FddError $r 0)) }
    }
    'install' {
        Write-Caution
        $null = Get-EseramStatus
        $cur = Get-EseramFile 'AUTOEXEC.BAS'
        if ($null -ne $cur -and -not (Test-OurAutoexec $cur)) {
            $hint = Get-AutoexecHint $cur
            if ($null -eq (Get-EseramFile 'AUTOEXEC.BAK')) {
                Send-EseramFile 'AUTOEXEC.BAK' $cur
                Write-Host "今の AUTOEXEC.BAS ($hint) を AUTOEXEC.BAK として残しました。"
            } elseif (-not $Force) {
                throw "今の AUTOEXEC.BAS ($hint) を残そうとしましたが、AUTOEXEC.BAK がすでにあります。上書きしてよければ -Force を付けてください"
            } else { Write-Host "今の AUTOEXEC.BAS ($hint) は残さずに置き換えます。" }
        }
        $bin = Join-Path $PSScriptRoot 'build\AIRDESK.BIN'
        if (-not (Test-Path $bin)) { throw 'build\AIRDESK.BIN がありません。先に .\build.ps1 でビルドしてください' }
        Send-EseramFile 'AIRDESK.BIN' ([IO.File]::ReadAllBytes($bin))
        Send-EseramFile 'AIRDESK.BAS' (ConvertTo-MsxBasic (Read-SourceBasic 'AIRDESK.BAS') 'src\AIRDESK.BAS')
        Send-EseramFile 'AUTOEXEC.BAS' (ConvertTo-MsxBasic (Read-SourceBasic 'AUTOEXEC.BAS') 'src\AUTOEXEC.BAS')
        $cat = Read-Catalog
        if ($null -eq $cat) { Write-Catalog ([pscustomobject]@{ Auto = ''; Wait = 3; Apps = @() }) }
        else {
            # 登録済みのアプリの起動ファイルを、メモリを戻してから戻る形に直す
            foreach ($a in @($cat.Apps) + @([pscustomobject]@{ Id = 'FDDLINK' })) {   # 一覧に出さない FDD リンクも
                $b = Get-EseramFile "$($a.Id).APP"
                if ($null -eq $b) { continue }
                $t = $sjis.GetString($b)
                $n = [regex]::Replace($t, $oldReturn, $returnLine.Replace("`n", "`r`n"))
                if ($n -ne $t) { Send-EseramFile "$($a.Id).APP" $sjis.GetBytes($n) -Quiet }
            }
        }
        # ファイラー (PC のフォルダを見る。PC 側は ERALauncher.exe の「PC フォルダ」タブ)
        Send-EseramFile 'AIRPC.BAS' (ConvertTo-MsxBasic (Read-SourceBasic 'AIRPC.BAS') 'src\AIRPC.BAS')
        Send-EseramFile 'AIRPC.APP' (New-Launcher ([pscustomobject]@{ Boot = 'RUN"AIRPC.BAS"'; Ini = 'AIRPC' }))
        $cat = Read-Catalog
        $pc = $cat.Apps | Where-Object { $_.Id -eq 'AIRPC' } | Select-Object -First 1
        if (-not $pc) {
            $cat.Apps.Insert(0, [pscustomobject]@{ Id = 'AIRPC'; Title = 'PCﾌｫﾙﾀﾞ' })
            Write-Catalog $cat
        }
        elseif ($pc.Title -ne 'PCﾌｫﾙﾀﾞ') { $pc.Title = 'PCﾌｫﾙﾀﾞ'; Write-Catalog $cat }   # 名前を変えたとき (PC ﾉ ﾌｫﾙﾀﾞ → PCﾌｫﾙﾀﾞ)
        Write-Host 'ランチャーを入れました。次は .\airdesk.ps1 add apps\*.ini でアプリを登録してください。' -ForegroundColor Green
    }
    { $_ -in 'add', 'push' } {
        if (-not $Items) { throw '登録するアプリの .ini を指定してください (例: .\airdesk.ps1 add apps\airframe.ini)' }
        $paths = @($Items | ForEach-Object { Get-ChildItem $_ -ErrorAction Stop } | ForEach-Object { $_.FullName })
        $apps = @($paths | ForEach-Object { Read-AppIni $_ })
        Write-Caution
        $cat = Get-InstalledCatalog
        # 空き容量 (容量不足の書き込みでも Pico が止まるので、先に確かめる)
        $need = 0
        foreach ($a in $apps) { foreach ($f in $a.Files) { $need += (Get-Item $f.Path).Length - (Get-EseramSize $f.Name) } }
        $free = [long](Get-EseramStatus).free_size
        if ($need + 4096 -gt $free) { throw "ESERAMair の空きが足りません (必要 約 $need バイト / 空き $free バイト)" }
        foreach ($a in $apps) {
            Write-Host "$($a.Id): $($a.Title)"
            foreach ($f in $a.Files) { Send-EseramFile $f.Name ([IO.File]::ReadAllBytes($f.Path)) }
            Send-EseramFile "$($a.Id).APP" (New-Launcher $a)
            $e = $cat.Apps | Where-Object { $_.Id -eq $a.Id }
            # hidden=1 (FDD リンクなど PC から起動するだけのもの) はランチャーの一覧に出さない
            if ($a.Hidden) { if ($e) { $cat.Apps.Remove($e); if ($cat.Auto -eq $a.Id) { $cat.Auto = '' } } }
            elseif ($e) { $e.Title = $a.Title } else { [void]$cat.Apps.Add([pscustomobject]@{ Id = $a.Id; Title = $a.Title }) }
        }
        Write-Catalog $cat
        Write-Host '登録しました。MSX のランチャーを開き直すと一覧に出ます。' -ForegroundColor Green
    }
    'remove' {
        if (-not $Items) { throw '外すアプリの ID を指定してください' }
        $cat = Get-InstalledCatalog
        foreach ($id in $Items) {
            $id = $id.ToUpper()
            $e = $cat.Apps | Where-Object { $_.Id -eq $id }
            if (-not $e) { throw "$id はランチャーにありません" }
            $cat.Apps.Remove($e)
            if ($cat.Auto -eq $id) { $cat.Auto = '' }
            Remove-EseramFile "$id.APP"
            Write-Host "$id をランチャーから外しました (アプリのファイルは残しています)。"
        }
        Write-Catalog $cat
    }
    'auto' {
        $cat = Get-InstalledCatalog
        if ($Items) {
            $id = $Items[0].ToUpper()
            if ($id -eq 'OFF') { $cat.Auto = '' }
            elseif (-not ($cat.Apps | Where-Object { $_.Id -eq $id })) { throw "$id はランチャーにありません (.\airdesk.ps1 list で確かめてください)" }
            else { $cat.Auto = $id }
        }
        if ($Wait -ge 0) { if ($Wait -gt 30) { throw '-Wait は 0〜30 秒にしてください' }; $cat.Wait = $Wait }
        Write-Catalog $cat
        if ($cat.Auto) { Write-Host "電源 ON の $($cat.Wait) 秒後に $($cat.Auto) を自動起動します (その間に何かキーを押すとランチャー)。" }
        else { Write-Host '自動起動しません (電源 ON でランチャーが開きます)。' }
    }
    'list' {
        $cat = Get-InstalledCatalog
        $ae = Get-EseramFile 'AUTOEXEC.BAS'
        if (-not (Test-OurAutoexec $ae)) {
            Write-Warning "AUTOEXEC.BAS がランチャーではありません (ほかのアプリのセットアップで書き換えられたようです)。.\airdesk.ps1 install で戻せます"
        }
        Write-Host ("自動起動: " + $(if ($cat.Auto) { "$($cat.Auto) ($($cat.Wait) 秒後)" } else { 'しない' }))
        if ($cat.Apps.Count -eq 0) { Write-Host '(アプリは登録されていません)' }
        foreach ($a in $cat.Apps) {
            $mark = if ($a.Id -eq $cat.Auto) { '*' } else { ' ' }
            $ok = if ($null -ne (Get-EseramFile "$($a.Id).APP")) { '' } else { '  ← 起動ファイルがありません (add し直してください)' }
            Write-Host ("{0} {1,-8} {2}{3}" -f $mark, $a.Id, $a.Title, $ok)
        }
    }
    default { throw "知らないコマンドです: $Command (install / add / auto / remove / list / fdd-write / fdd-read / fdd-format)" }
}
