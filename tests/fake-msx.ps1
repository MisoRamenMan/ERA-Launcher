# Test only: plays the MSX side (FDDLINK.BIN, and the launcher AIRDESK.BAS with -Menu) against the mock ESERAMair (REST).
# The floppy is a file. Stops when FAKE.QUIT appears on the mock, or after 180 s.
#  -Menu: start in the launcher. "AIRDESK <seq> RUN FDDLINK" starts the FDD link (writes READY), FDDLINK QUIT goes back.
#   RUN TEST2 starts an app that answers AIRDESK QUIT; RUN TEST1 starts one that answers nothing.
param([int]$Port, [string]$Floppy, [switch]$Refuse, [switch]$Protect, [string]$Choices = '1 - 1 side|2 - 2 sides|', [switch]$Menu)
$ErrorActionPreference = 'Stop'
$base = "http://localhost:$Port/fat/files"
function Get-F([string]$n) { try { ,(Invoke-WebRequest "$base/$n" -UseBasicParsing -TimeoutSec 5).Content } catch { $null } }
function Put-F([string]$n, [byte[]]$b) { $null = Invoke-WebRequest "$base/$n" -Method Post -Body $b -UseBasicParsing -TimeoutSec 5 }
function Sts([int]$s, [string]$t) { Put-F 'DCPY.STS' ([Text.Encoding]::ASCII.GetBytes("FDDLINK $s $t`r`n")) }
function Seq-Of([string]$file, [string]$magic) {
    $r = Get-F $file
    if ($r -and [Text.Encoding]::ASCII.GetString($r) -match "^$magic (\d+)") { return [int]$Matches[1] }
    -1
}
$state = if ($Menu) { 'menu' } else { 'fdd' }
$last = Seq-Of 'DCPY.REQ' 'FDDLINK'
$mlast = Seq-Of 'AIRDESK.REQ' 'AIRDESK'
$end = (Get-Date).AddSeconds(180)
while ((Get-Date) -lt $end) {
    if (Get-F 'FAKE.QUIT') { break }
    Start-Sleep -Milliseconds 100
    if ($state -in 'menu', 'qapp') {
        $r = Get-F 'AIRDESK.REQ'
        if (-not $r -or [Text.Encoding]::ASCII.GetString($r).Trim() -notmatch '^AIRDESK (\d+) (\w+) ?(.*)$') { continue }
        $s = [int]$Matches[1]; $cmd = $Matches[2]; $arg = $Matches[3]
        if ($s -eq $mlast) { continue }
        $mlast = $s
        if ($state -eq 'qapp') {                    # an app that supports QUIT from the PC
            $ans = switch ($cmd) { 'QUIT' { 'OK' } 'HOLD' { 'HOLD' } default { 'BUSY' } }
            Put-F 'AIRDESK.STS' ([Text.Encoding]::ASCII.GetBytes("AIRDESK $s $ans`r`n" + [char]0x1A))
            if ($ans -eq 'OK') { Start-Sleep -Milliseconds 500; $mlast = Seq-Of 'AIRDESK.REQ' 'AIRDESK'; $state = 'menu' }
            continue
        }
        $ans = switch ($cmd) { 'HOLD' { 'HOLD' } 'QUIT' { 'MENU' } 'RUN' { if ($arg -in 'FDDLINK', 'TEST1', 'TEST2') { 'OK' } else { 'NOAPP' } } default { 'COMMAND' } }
        Put-F 'AIRDESK.STS' ([Text.Encoding]::ASCII.GetBytes("AIRDESK $s $ans`r`n" + [char]0x1A))
        if ($ans -eq 'OK') {
            if ($arg -eq 'FDDLINK') {
                Start-Sleep -Milliseconds 500
                $last = Seq-Of 'DCPY.REQ' 'FDDLINK'
                Sts ([Math]::Max(0, $last)) 'READY'
                $state = 'fdd'
            } elseif ($arg -eq 'TEST2') { $state = 'qapp' }
            else { $state = 'app' }                 # TEST1: an app that does not answer the PC
        }
        continue
    }
    if ($state -ne 'fdd') { continue }
    $r = Get-F 'DCPY.REQ'
    if (-not $r) { continue }
    $t = [Text.Encoding]::ASCII.GetString($r).Trim()
    if ($t -notmatch '^FDDLINK (\d+) (\w+)(.*)$') { continue }
    $s = [int]$Matches[1]; $cmd = $Matches[2]; $a = @($Matches[3].Trim() -split ' ' | Where-Object { $_ } | ForEach-Object { [int]$_ })
    if ($s -eq $last) { continue }
    $last = $s
    $fl = [IO.File]::ReadAllBytes($Floppy)
    $total = $fl.Length / 512
    switch ($cmd) {
        'INFO' { Sts $s "INFO $total $($fl[0x15])" }
        'PING' { Sts $s 'DONE' }
        'QUIT' {
            Sts $s 'DONE'
            Start-Sleep -Milliseconds 300
            $mlast = Seq-Of 'AIRDESK.REQ' 'AIRDESK'
            $state = 'menu'
        }
        'WRITE' {
            if ($a[1] -eq 0) {
                if ($total -ne $a[3]) { Sts $s "ERR FORMAT $total"; break }
                Sts $s 'BUSY CONFIRM'; Start-Sleep -Milliseconds 600
                if ($Refuse) { Sts $s 'ABORT'; break }
            }
            $d = Get-F 'DCPY.DAT'
            if (-not $d) { Sts $s 'ERR NODATA'; break }
            [Array]::Copy([byte[]]$d, 0, $fl, $a[1] * 512, $a[2] * 512)
            [IO.File]::WriteAllBytes($Floppy, $fl)
            Sts $s 'DONE'
        }
        'READ' {
            $part = New-Object byte[] ($a[2] * 512)
            [Array]::Copy($fl, $a[1] * 512, $part, 0, $part.Length)
            Put-F 'DCPY.DAT' $part
            Sts $s 'DONE'
        }
        'FORMAT' {
            if ($a[0] -eq 0) { Sts $s "CHOICES $Choices"; break }
            if ($a[0] -gt 9) { Sts $s 'ERR CHOICE'; break }
            Sts $s 'BUSY CONFIRM'; Start-Sleep -Milliseconds 600
            if ($Refuse) { Sts $s 'ABORT'; break }
            if ($Protect) { Sts $s 'ERR FMTFAIL 0'; break }
            $n = if ($a[0] -eq 1) { 720 } else { 1440 }
            $fl = New-Object byte[] ($n * 512)
            $fl[0x13] = $n -band 255; $fl[0x14] = $n -shr 8; $fl[0x15] = if ($n -eq 720) { 0xF8 } else { 0xF9 }
            [IO.File]::WriteAllBytes($Floppy, $fl)
            Sts $s 'DONE'
        }
        default { Sts $s 'ERR COMMAND' }
    }
}
