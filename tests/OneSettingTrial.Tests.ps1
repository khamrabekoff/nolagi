# Uses the built asInvoker assembly as a library. Does not run Nolagi's entrypoint or change Windows.
param([string]$AssemblyPath = (Join-Path $PSScriptRoot '..\dist\Nolagi.exe'))
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).ProviderPath)
function New-Run([int]$Minute,[double]$Avg,[double]$Low,[string[]]$Ids,[string]$Game='cs2',[string]$Scene='Dust II route',[string]$Source='DXGI'){
    $r=New-Object Pckit.FpsRun
    $r.Game=$Game; $r.Scene=$Scene; $r.Source=$Source
    $r.At=([datetime]'2026-12-16T12:00:00Z').AddMinutes($Minute)
    $r.Seconds=90; $r.Frames=12000; $r.Avg=$Avg; $r.Low1=$Low; $r.Settings=$Ids
    return $r
}
function Result([object[]]$Runs) {
   $typed=New-Object 'System.Collections.Generic.List[Pckit.FpsRun]'
   foreach($run in $Runs){ $typed.Add($run) }
   return [Pckit.OneSettingTrial]::Evaluate($typed)
}
function Expect([string]$Name,$Actual,$Wanted){
    if($Actual -ne $Wanted){ throw "$Name expected $Wanted; got $Actual" }
    Write-Output "PASS $Name"
}
$base=@((New-Run 1 190 105 @()),(New-Run 2 192 106 @()),(New-Run 3 191 107 @()))
$better=@((New-Run 4 203 117 @('one') 'CS2.EXE'),(New-Run 5 205 119 @('one') 'CS2.EXE'),(New-Run 6 204 118 @('one') 'CS2.EXE'))
# Real captured names are consistently stored as process name, not mixed stem vs .exe.
foreach($r in $better){ $r.Game='cs2' }
Expect no-cs2 (Result @((New-Run 99 200 100 @() 'dota2'))).State NoCapture
Expect named-route (Result @((New-Run 99 200 100 @() 'cs2' ''))).State NameScene
Expect complete-base (Result $base).State BaselineReady
Expect need-repeats (Result ($base+@($better[0]))).State NeedRepeat
$r=Result ($base+$better)
Expect one-improved $r.State Better
Expect identifies-setting $r.SettingId one
Expect added-id $r.Added $true
Expect read-only-undo-link-eligibility $r.CanReviewUndo $true
$m=@((New-Run 4 203 117 @('one','two')),(New-Run 5 205 119 @('one','two')),(New-Run 6 204 118 @('one','two')))
Expect multiple-identified (Result ($base+$m)).State MultipleChanges
$w=@((New-Run 4 180 95 @('one')),(New-Run 5 179 93 @('one')),(New-Run 6 181 94 @('one')))
Expect worse (Result ($base+$w)).State Worse
$mix=@((New-Run 4 203 95 @('one')),(New-Run 5 205 93 @('one')),(New-Run 6 204 94 @('one')))
Expect mixed (Result ($base+$mix)).State Mixed
$same=@((New-Run 4 192 106 @('one')),(New-Run 5 191 107 @('one')),(New-Run 6 191 105 @('one')))
Expect negligible (Result ($base+$same)).State Unchanged
$u=@((New-Run 4 190 108 @('one')),(New-Run 5 205 107 @('one')),(New-Run 6 204 134 @('one')))
Expect unstable (Result ($base+$u)).State Inconclusive
$outlier=New-Run 8 301 199 @('other') 'cs2' 'Different scene'
Expect does-not-merge-different-scenes (Result ($base+$better+@($outlier))).State NeedBaseline
$old=New-Run 10 180 100 @()
$old.Settings=$null
Expect unknown-settings-rejected (Result ($base+@($old))).State NeedBaseline
$other=@((New-Run 4 203 117 @('one') 'cs2' 'Dust II route' 'DxgKrnl'),(New-Run 5 205 119 @('one') 'cs2' 'Dust II route' 'DxgKrnl'),(New-Run 6 204 118 @('one') 'cs2' 'Dust II route' 'DxgKrnl'))
Expect different-capture-source-not-compared (Result ($base+$other)).State BaselineReady
