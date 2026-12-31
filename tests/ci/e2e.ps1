#Requires -Version 5.1
# Сквозная проверка на одноразовой Windows (GitHub Actions): применить → проверить → откатить всё → сравнить с исходным,
# затем установка, регистрация и тихое удаление настоящего Nolagi.exe. МЕНЯЕТ СИСТЕМУ, поэтому на обычном ПК не запускается.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Только для одноразовой Windows в GitHub Actions.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$payload = Join-Path $repo 'app\obj\payload'
$exe = Join-Path $repo 'dist\Nolagi.exe'
foreach ($p in $payload, $exe) { if (-not (Test-Path -LiteralPath $p)) { throw "Сначала соберите программу: нет $p" } }
$script:Fail = 0
function Check { param([string]$Name, [bool]$Ok, [string]$Info = '') if ($Ok) { Write-Host "PASS  $Name" } else { $script:Fail++; Write-Host "FAIL  $Name  $Info" } }

# команда моста отдельным процессом — ровно так её запускает окно программы
function Invoke-Bridge {
    param([string]$Cmd, [string[]]$Ids, [switch]$NoRestorePoint)
    $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', "$payload\app\bridge.ps1", '-Cmd', $Cmd)
    $file = $null
    if ($Ids) { $file = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N') + '.json'); [IO.File]::WriteAllText($file, (ConvertTo-Json -InputObject @($Ids) -Compress)); $a += '-IdsFile', $file }
    if ($NoRestorePoint) { $a += '-NoRestorePoint' }
    $old = [Console]::OutputEncoding; [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
    try { $lines = @(& powershell.exe @a) } finally { [Console]::OutputEncoding = $old; if ($file) { Remove-Item -LiteralPath $file -Force } }
    $msgs = @($lines | Where-Object { $_ -like '{*' } | ForEach-Object { ConvertFrom-Json $_ })
    [pscustomobject]@{ Items = @($msgs | Where-Object { $_.t -eq 'item' }); Result = ($msgs | Where-Object { $_.t -eq 'result' } | Select-Object -Last 1); Error = ($msgs | Where-Object { $_.t -eq 'error' } | Select-Object -Last 1) }
}

foreach ($f in Get-ChildItem "$payload\engine" -Filter *.ps1) { . $f.FullName }
$catalog = @(Get-PckitActions -Directory "$payload\data" | Where-Object { -not $_.myth })
function Get-Snapshot {
    $m = [ordered]@{ plan = [string](Get-PckitActivePowerPlan) }
    foreach ($s in @($catalog | ForEach-Object { $_.steps })) {
        if ($s.type -eq 'reg') { $v = Get-PckitRegState -Path ([string]$s.path) -Name ([string]$s.name); $m["$($s.path)::$($s.name)"] = $(if ($v.Exists) { "$($v.Kind):$(@($v.Value) -join ',')" } else { '-' }) }
        elseif ($s.type -eq 'service') { $m["svc:$($s.name)"] = [string](Get-PckitServiceInfo -Name ([string]$s.name)).Mode }
        elseif ($s.type -eq 'task') { $t = Get-PckitTaskByPath -Path ([string]$s.path); $m["task:$($s.path)"] = $(if ($t) { [string]($t.State -eq 'Disabled') } else { '-' }) }
    }
    return $m
}

Write-Host '===== подбор и применение'
$scan = Invoke-Bridge 'scan'
Check 'scan вернул настройки' ($scan.Result -and @($scan.Result.actions).Count -gt 60) ($scan.Error.msg)
$rows = @($scan.Result.actions)
Check 'на чистой Windows есть рекомендации' (@($rows | Where-Object recommended).Count -ge 4) ((@($rows | Where-Object recommended).id) -join ', ')
$pick = @($rows | Where-Object { $_.status -in 'notApplied', 'partial' -and $_.risk -eq 'low' -and -not $_.expert -and -not $_.danger -and -not $_.needsSteamClosed })
$before = Get-Snapshot
# До создания точки восстановления или применения должна срабатывать защита постоянного хранилища.
$real = $env:ProgramData
$unavailable = Join-Path $env:TEMP ('blocked-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($unavailable)
[IO.File]::WriteAllText((Join-Path $unavailable 'pckit'), 'occupied')
try {
    $env:ProgramData = $unavailable
    $blocked = Invoke-Bridge 'apply' @($pick[0].id)
    Check 'журнал недоступен — работу не начинали' ($blocked.Error.msg -match 'истори|журнал' -and -not $blocked.Items.Count -and $blocked.Error.code -ne 'restorepoint') $blocked.Error.msg
    Check 'нет запасного журнала в пакете' (-not (Test-Path -LiteralPath (Join-Path $payload 'state')))
} finally { $env:ProgramData = $real }
$first = Invoke-Bridge 'apply' @($pick[0].id)
if ($first.Error) { Check 'нет точки восстановления: код ошибки и ничего не изменено' ($first.Error.code -eq 'restorepoint' -and -not $first.Items.Count) ($first.Error.msg) }
$apply = Invoke-Bridge 'apply' @($pick.id) -NoRestorePoint
Check 'apply завершился' ([bool]$apply.Result) ($apply.Error.msg)
$bad = @($apply.Items | Where-Object { -not $_.ok })
foreach ($b in $bad) { Write-Host "  не применилось: $($b.id): $($b.msg)" }
Check "применилось почти всё ($($pick.Count - $bad.Count) из $($pick.Count))" ($bad.Count -le [math]::Ceiling($pick.Count * 0.1))
$recBad = @($bad | Where-Object { $id = $_.id; @($rows | Where-Object { $_.id -eq $id -and $_.recommended }).Count })
Check 'все рекомендации применились' ($recBad.Count -eq 0) (($recBad | ForEach-Object { "$($_.id): $($_.msg)" }) -join '; ')
Check 'журнал отката не пуст' ($apply.Result.undoCount -gt 0)

Write-Host '===== откат'
$undo = Invoke-Bridge 'undoall'
foreach ($b in @($undo.Items | Where-Object { -not $_.ok })) { Write-Host "  не вернулось: $($b.id): $($b.msg)" }
Check 'вернулось всё' ($undo.Result -and $undo.Result.failed -eq 0 -and $undo.Result.undoCount -eq 0) ($undo.Error.msg)
$after = Get-Snapshot
$diff = @($before.Keys | Where-Object { $before[$_] -ne $after[$_] } | ForEach-Object { "$($_): было $($before[$_]), стало $($after[$_])" })
$diff | ForEach-Object { Write-Host "  $_" }
Check 'Windows в исходном состоянии' ($diff.Count -eq 0)

Write-Host '===== установка и удаление'
$inst = Join-Path $env:ProgramFiles 'Nolagi\Nolagi.exe'
$key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Nolagi'
$copy = Join-Path $env:TEMP 'Nolagi.exe'; Copy-Item -LiteralPath $exe -Destination $copy -Force
Start-Process -FilePath $copy -ArgumentList '/tray'
for ($i = 0; $i -lt 60 -and -not ((Test-Path -LiteralPath $inst) -and (Test-Path $key)); $i++) { Start-Sleep -Milliseconds 500 }
Check 'программа установилась' ((Test-Path -LiteralPath $inst) -and (Test-Path $key))
Check 'установлен тот же файл' ((Get-FileHash -LiteralPath $inst).Hash -eq (Get-FileHash -LiteralPath $exe).Hash)
Check 'есть тихое удаление' ((Get-ItemProperty $key).QuietUninstallString -like '*/uninstall /quiet')
Start-Sleep 6
Get-Process Nolagi -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 1
$p = Start-Process -FilePath $inst -ArgumentList '/uninstall', '/quiet' -PassThru
Check 'удаление завершилось' ($p.WaitForExit(30000))
Check 'папка, запись и ярлык убраны' (-not (Test-Path -LiteralPath (Split-Path $inst)) -and -not (Test-Path $key) -and -not (Test-Path (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Nolagi.lnk')))

if ($script:Fail) { Write-Host "Провалено: $script:Fail"; exit 1 }
Write-Host 'Сквозная проверка пройдена'
