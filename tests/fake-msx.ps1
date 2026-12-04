# Test only: plays the MSX side of FDDLINK.BIN against the mock ESERAMair (REST).
# The floppy is a file. Stops when FAKE.QUIT appears on the mock, or after 120 s.
param([int]$Port, [string]$Floppy, [switch]$Refuse)
$ErrorActionPreference = 'Stop'
$base = "http://localhost:$Port/fat/files"
function Get-F([string]$n) { try { ,(Invoke-WebRequest "$base/$n" -UseBasicParsing -TimeoutSec 5).Content } catch { $null } }
function Put-F([string]$n, [byte[]]$b) { $null = Invoke-WebRequest "$base/$n" -Method Post -Body $b -UseBasicParsing -TimeoutSec 5 }
function Sts([int]$s, [string]$t) { Put-F 'DCPY.STS' ([Text.Encoding]::ASCII.GetBytes("FDDLINK $s $t`r`n")) }
$last = -1
$r = Get-F 'DCPY.REQ'
if ($r -and [Text.Encoding]::ASCII.GetString($r) -match '^FDDLINK (\d+)') { $last = [int]$Matches[1] }
$end = (Get-Date).AddSeconds(120)
while ((Get-Date) -lt $end) {
    if (Get-F 'FAKE.QUIT') { break }
    Start-Sleep -Milliseconds 100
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
        default { Sts $s 'ERR COMMAND' }
    }
}
