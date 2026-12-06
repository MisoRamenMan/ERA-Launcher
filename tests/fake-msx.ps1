# Test only: plays the MSX side (the launcher AIRDESK.BAS / AIRDESK.BIN) against the mock ESERAMair (REST).
# Stops when FAKE.QUIT appears on the mock, or after 180 s.
#  Starts in the launcher menu. RUN TEST2 starts an app that answers AIRDESK QUIT; RUN TEST1 starts one that answers nothing.
param([int]$Port)
$ErrorActionPreference = 'Stop'
$base = "http://localhost:$Port/fat/files"
function Get-F([string]$n) { try { ,(Invoke-WebRequest "$base/$n" -UseBasicParsing -TimeoutSec 5).Content } catch { $null } }
function Put-F([string]$n, [byte[]]$b) { $null = Invoke-WebRequest "$base/$n" -Method Post -Body $b -UseBasicParsing -TimeoutSec 5 }
function Seq-Of([string]$file, [string]$magic) {
    $r = Get-F $file
    if ($r -and [Text.Encoding]::ASCII.GetString($r) -match "^$magic (\d+)") { return [int]$Matches[1] }
    -1
}
$state = 'menu'
$mlast = Seq-Of 'AIRDESK.REQ' 'AIRDESK'
$end = (Get-Date).AddSeconds(180)
while ((Get-Date) -lt $end) {
    if (Get-F 'FAKE.QUIT') { break }
    Start-Sleep -Milliseconds 100
    if ($state -eq 'app') { continue }              # TEST1: an app that does not answer the PC
    $r = Get-F 'AIRDESK.REQ'
    if (-not $r -or [Text.Encoding]::ASCII.GetString($r).Trim() -notmatch '^AIRDESK (\d+) (\w+) ?(.*)$') { continue }
    $s = [int]$Matches[1]; $cmd = $Matches[2]; $arg = $Matches[3]
    if ($s -eq $mlast) { continue }
    $mlast = $s
    if ($state -eq 'qapp') {                        # an app that supports QUIT from the PC
        $ans = switch ($cmd) { 'QUIT' { 'OK' } 'HOLD' { 'HOLD' } default { 'BUSY' } }
        Put-F 'AIRDESK.STS' ([Text.Encoding]::ASCII.GetBytes("AIRDESK $s $ans`r`n" + [char]0x1A))
        if ($ans -eq 'OK') { Start-Sleep -Milliseconds 500; $mlast = Seq-Of 'AIRDESK.REQ' 'AIRDESK'; $state = 'menu' }
        continue
    }
    $ans = switch ($cmd) { 'HOLD' { 'HOLD' } 'QUIT' { 'MENU' } 'RUN' { if ($arg -in 'TEST1', 'TEST2') { 'OK' } else { 'NOAPP' } } default { 'COMMAND' } }
    Put-F 'AIRDESK.STS' ([Text.Encoding]::ASCII.GetBytes("AIRDESK $s $ans`r`n" + [char]0x1A))
    if ($ans -eq 'OK') { $state = if ($arg -eq 'TEST2') { 'qapp' } else { 'app' } }
}
