<#
  ERA Launcher (仮) — ESERAMair のランチャーを PC から操作する

  使い方:
    .\airdesk.ps1 install                 AUTOEXEC.BAS をランチャーにする (一度だけ)
    .\airdesk.ps1 add apps\airframe.ini   アプリを登録・最新版を書き込む (何度でも。複数指定可)
    .\airdesk.ps1 remove AIRFRAME         ランチャーから外す (アプリのファイルは残す)
    .\airdesk.ps1 list                    ランチャーの中身を表示

  共通: -HostName (既定 eseram.local。環境変数 AIRDESK_HOST でも指定可) -Port (既定 8080)

  注意: MSX がディスクを読んでいる最中に書き込むと ESERAMair の Pico が止まることがある。
        書き込むときは MSX をランチャーのメニュー画面か BASIC の Ok で止めておくこと。
#>
param(
    [Parameter(Position = 0)][string]$Command = 'list',
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)][string[]]$Items,
    [string]$HostName = $(if ($env:AIRDESK_HOST) { $env:AIRDESK_HOST } else { 'eseram.local' }),
    [int]$Port = 8080,
    [switch]$Force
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
#  1 行目 AIRDESK1 / 2・3 行目 前の版の自動起動 (2026-12-14 にやめた。読み飛ばす) / 4 行目から "ID,タイトル" か "ID,タイトル,場所" (場所は ERALauncher.exe の SD カードのアプリ)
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
        if ($p -le 0) { continue }
        $rest = $l.Substring($p + 1)
        $loc = ''
        # 最後の "," のあとが "S<パス>" "D<パス>" "W<パス>" (B:\... など) なら場所 (ここで登録したタイトルには "," があることがある)
        if ($rest -match '^(.*),([SDW][A-Za-z]:\\.*)$') { $rest = $Matches[1]; $loc = $Matches[2].Trim() }
        [void]$apps.Add([pscustomobject]@{ Id = $l.Substring(0, $p); Title = $rest; Loc = $loc })
    }
    [pscustomobject]@{ Apps = $apps }
}
function Write-Catalog($Cat) {
    $lines = @($catMagic, '', '0') + @($Cat.Apps | ForEach-Object { "$($_.Id),$($_.Title)" + $(if ($_.Loc) { ",$($_.Loc)" } else { '' }) })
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
            if ($n -in 'AUTOEXEC.BAS', 'AIRDESK.BAS', 'AIRDESK.BIN', 'AIRDESK.MEM', 'AIRDESK.REQ', 'AIRDESK.STS', 'AIRDESK.SDC', $catName, "$id.APP") { throw "$n は ERA Launcher が使う名前なので書き込めません" }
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

switch ($Command.ToLower()) {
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
        if ($null -eq $cat) { Write-Catalog ([pscustomobject]@{ Apps = @() }) }
        else {
            # 登録済みのアプリの起動ファイルを、メモリを戻してから戻る形に直す
            foreach ($a in @($cat.Apps)) {
                $b = Get-EseramFile "$($a.Id).APP"
                if ($null -eq $b) { continue }
                $t = $sjis.GetString($b)
                $n = [regex]::Replace($t, $oldReturn, $returnLine.Replace("`n", "`r`n"))
                if ($n -ne $t) { Send-EseramFile "$($a.Id).APP" $sjis.GetBytes($n) -Quiet }
            }
        }
        # 前の版の PCﾌｫﾙﾀﾞ (ファイラー。2026-12 にやめた) を片付ける。PC フォルダから送った写しは利用者のファイルかもしれないので消さない
        $cat = Read-Catalog
        if (@($cat.Apps | Where-Object { $_.Id -eq 'AIRPC' }).Count -gt 0) {
            $keep = New-Object Collections.ArrayList
            foreach ($a in $cat.Apps) { if ($a.Id -ne 'AIRPC') { [void]$keep.Add($a) } }
            $cat.Apps = $keep
            Write-Catalog $cat
            Write-Host '前の版の PCﾌｫﾙﾀﾞ をランチャーから外しました。'
        }
        foreach ($n in 'AIRPC.BAS', 'AIRPC.APP', 'AIRRUN.BAS', 'AIRFD.BIN', 'AIRFS.REQ', 'AIRFS.STS', 'AIRFS.LST', 'AIRFS.CAC') {
            if ((Get-EseramSize $n) -gt 0) { Remove-EseramFile $n; Write-Host "  前の版のファイルを消しました: $n" }
        }
        # 前の版の FDD リンク (DSK <-> FDD。2026-12 にやめた、DiskPort に任せる) も消す
        foreach ($n in 'FDDLINK.BIN', 'FDDLINK.APP', 'DCPY.REQ', 'DCPY.STS', 'DCPY.DAT') {
            if ((Get-EseramSize $n) -gt 0) { Remove-EseramFile $n; Write-Host "  前の版のファイルを消しました: $n" }
        }
        Write-Host 'ランチャーを入れました。次は .\airdesk.ps1 add apps\*.ini でアプリを登録してください。' -ForegroundColor Green
    }
    { $_ -in 'add', 'push' } {
        if (-not $Items) { throw '登録するアプリの .ini を指定してください (例: .\airdesk.ps1 add apps\airframe.ini)' }
        $paths = @($Items | ForEach-Object { Get-ChildItem $_ -ErrorAction Stop } | ForEach-Object { $_.FullName })
        $apps = @($paths | ForEach-Object { Read-AppIni $_ })
        Write-Caution
        $cat = Get-InstalledCatalog
        # SD カードに置いたアプリ (場所の欄があるもの) は、ここで書くと ESERAMair に戻ってしまうので断る
        foreach ($a in $apps) {
            $e = $cat.Apps | Where-Object { $_.Id -eq $a.Id }
            if ($e -and $e.Loc) { throw "$($a.Id) は SD カードに置いたアプリです。ERALauncher.exe で更新してください" }
        }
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
            # hidden=1 (PC から起動するだけのもの) はランチャーの一覧に出さない
            if ($a.Hidden) { if ($e) { $cat.Apps.Remove($e) } }
            elseif ($e) { $e.Title = $a.Title } else { [void]$cat.Apps.Add([pscustomobject]@{ Id = $a.Id; Title = $a.Title; Loc = '' }) }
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
            Remove-EseramFile "$id.APP"
            Write-Host "$id をランチャーから外しました (アプリのファイルは残しています)。"
        }
        Write-Catalog $cat
    }
    'list' {
        $cat = Get-InstalledCatalog
        $ae = Get-EseramFile 'AUTOEXEC.BAS'
        if (-not (Test-OurAutoexec $ae)) {
            Write-Warning "AUTOEXEC.BAS がランチャーではありません (ほかのアプリのセットアップで書き換えられたようです)。.\airdesk.ps1 install で戻せます"
        }
        if ($cat.Apps.Count -eq 0) { Write-Host '(アプリは登録されていません)' }
        foreach ($a in $cat.Apps) {
            $mark = if ($a.Loc) { 'SD' } else { 'A:' }
            $ok = if ($null -ne (Get-EseramFile "$($a.Id).APP")) { '' } else { '  ← 起動ファイルがありません (add し直してください)' }
            Write-Host ("{0} {1,-8} {2}{3}{4}" -f $mark, $a.Id, $a.Title, $(if ($a.Loc) { "  ($($a.Loc.Substring(1)))" } else { '' }), $ok)
        }
    }
    default { throw "知らないコマンドです: $Command (install / add / remove / list)" }
}
