#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'engine\RestorePoint.ps1')

# No access to real restore settings or snapshots.
function Get-Item { throw 'Mock registry is read-only' }
function New-ItemProperty { throw 'Unexpected registry write' }
function Remove-ItemProperty { throw 'Unexpected registry write' }
function Enable-ComputerRestore { throw 'Unexpected enable' }
function Checkpoint-Computer { $script:created++ }
function Start-Sleep { $script:waits++ }
function Get-ComputerRestorePoint {
    if ($script:created -and $script:waits -ge $script:delay) { return $script:fresh }
    return $script:current
}
$script:fresh = [pscustomobject]@{ Count=0; SequenceNumber=77; CreationTime=(Get-Date).AddMinutes(-1); Description='new' }
$script:current = $null
$script:created = 0
$script:waits = 0
$script:delay = 0
if ((Get-PckitRestorePoints -Count 1).Count -ne 0) { throw 'Empty list' }
$r = New-PckitRestorePoint -Run
if ($r.Status -ne 'created' -or $r.Last.SequenceNumber -ne 77) { throw 'First point' }
$script:created = 0
$script:current = $script:fresh
$r = New-PckitRestorePoint -Run
if ($r.Status -ne 'exists' -or $script:created) { throw 'Fresh point must be reused' }
$script:current = [pscustomobject]@{ Count=0; SequenceNumber=76; CreationTime=(Get-Date).AddHours(-3); Description='old' }
$script:delay = 2
$r = New-PckitRestorePoint -Run
if ($r.Status -ne 'created' -or $script:created -ne 1 -or $script:waits -ne 2) { throw 'Delayed WMI visibility' }
$script:delay = 100
$script:waits = 0
$r = New-PckitRestorePoint -Run
if ($r.Status -ne 'throttled' -or $script:waits -ne 4) { throw 'Unconfirmed changes must remain blocked' }
Write-Host 'Restore points OK'
