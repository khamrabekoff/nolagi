#Requires -Version 5.1
# Реальные записи в выделенный ключ одноразовой машины. Мост и движок из сборки.
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Только для одноразовой Windows GitHub Actions.' }
$root = Split-Path (Split-Path $PSScriptRoot)
$payload = Join-Path $root 'app\obj\payload'
. "$payload\engine\Common.ps1"
$base = Join-Path $env:TEMP ('NolagiOps-' + [guid]::NewGuid().ToString('N'))
$env:NolagiTestPayload = $payload
foreach ($part in 'data','engine','state') { [void][IO.Directory]::CreateDirectory("$base\$part") }
$key = 'HKCU:\Software\NolagiOps-' + [guid]::NewGuid().ToString('N')
New-Item -Path $key | Out-Null
@(
    @{ id='fixture.a'; title='Первая'; steps=@(@{type='reg';path=$key;name='A';value=1},@{type='reg';path=$key;name='B';value=2}) }
    @{ id='fixture.b'; title='Вторая'; steps=@(@{type='regkv';path=$key;name='C';key='GpuPreference';value='2'}) }
) | ConvertTo-Json -Depth 8 | Set-Content "$base\data\actions.json" -Encoding UTF8
# Обрыв отдельного процесса после каждого атомарного сохранения и каждой записи в реестр.
$bootstrap = @'
foreach ($scriptFile in Get-ChildItem "$env:NolagiTestPayload\engine" -Filter *.ps1) { . $scriptFile.FullName }
$script:PckitStateRoot = Join-Path $Root 'state'
function Get-PckitHardwareProfile { [pscustomobject]@{} }
function Get-PckitActionAdvice { $null }
$originalSave = ${function:Save-PckitJournal}
$originalWrite = ${function:Set-PckitRegValueRaw}
$originalDelete = ${function:Remove-PckitRegValueRaw}
$script:point=0
function Test-Checkpoint {
    $script:point++
    if ($script:point -eq [int]$env:NolagiStopAt) { [Environment]::Exit(76) }
}
function Save-PckitJournal { param($Journal) & $originalSave -Journal $Journal; Test-Checkpoint }
function Set-PckitRegValueRaw { param($Path,$Name,$Value,$Type) & $originalWrite $Path $Name $Value $Type; Test-Checkpoint }
function Remove-PckitRegValueRaw { param($Path,$Name) & $originalDelete $Path $Name; Test-Checkpoint }
'@
[IO.File]::WriteAllText("$base\engine\bootstrap.ps1",$bootstrap)
function Run-Bridge($command,$ids,[int]$stop=0) {
    $env:NolagiStopAt = [string]$stop
    $path = "$base\ids.json"
    [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject @($ids)))
    $lines = @(Invoke-PckitNative { & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$payload\app\bridge.ps1" -Cmd $command -IdsFile $path -Root $base -NoRestorePoint } -WithErrors)
    if ($LASTEXITCODE -eq 76) { return $null }
    $msg = @($lines | Where-Object { $_ -like '{*' } | ForEach-Object { $_ | ConvertFrom-Json })
    $result = $msg | Where-Object t -eq result | Select-Object -Last 1
    if (-not $result -or $LASTEXITCODE) { throw "$command / $stop / $lines" }
    return $result
}
function Read-State { [IO.File]::ReadAllText("$base\state\undo.json") | ConvertFrom-Json }
function Assert-Applied {
    $j=Read-State
    $now=Get-ItemProperty -LiteralPath $key
    if ($now.A -ne 1 -or $now.B -ne 2 -or $now.C -cne 'Other=1;GpuPreference=2;' -or $j.pending -or $j.registry.Count -ne 3 -or
        @($j.registry | Where-Object { -not $_.verified -or -not $_.expectedType -or -not $_.operationId }).Count -or @($j.registry.operationId | Sort-Object -Unique).Count -ne 1) { throw "Не закончено применение $point / $($j|ConvertTo-Json -Depth 6)" }
}
function Assert-Restored {
    $j=Read-State
    $now=Get-ItemProperty -LiteralPath $key
    if ($now.A -or $now.B -or $now.C -cne 'Other=1;' -or $j.pending -or $j.registry.Count) { throw "Не закончен возврат $point / $($j|ConvertTo-Json -Depth 6)" }
}
Set-ItemProperty $key -Name C -Value 'Other=1;' -Type String
$ids=@('fixture.a','fixture.b')
foreach ($op in 'apply','undo-operation') {
    for ($point=1; $point -le 30; $point++) {
        $argsForOp=$ids
        if ($op -eq 'undo-operation') {
            $applied = Run-Bridge apply $ids
            $argsForOp=@($applied.operationId)
        }
        $result = Run-Bridge $op $argsForOp $point
        $state=Read-State
        if ($state.pending) {
            $history = Run-Bridge history @()
            if ($history.pending.id -ne $state.pending.id) { throw 'Не замечена прерванная операция' }
            $null=Run-Bridge resume @($state.pending.id)
        }
        if ($op -eq 'apply') {
            Assert-Applied
            $null=Run-Bridge undoall @()
        }
        Assert-Restored
        if ($result) { break }
    }
    if ($point -lt 7 -or $point -gt 30) { throw "Не пройдены все точки $op" }
    Write-Host "PASS $op interruptions $($point-1)"
}
$applied=Run-Bridge apply $ids
Set-ItemProperty $key -Name A -Type DWord -Value 99
Set-ItemProperty $key -Name C -Type String -Value 'Other=7;GpuPreference=2;Manual=1;'
$hist=Run-Bridge history @()
if (@($hist.operations[0].actions.steps | Where-Object status -eq conflict).Count -ne 1) { throw 'История не показала ручную правку' }
$undo=Run-Bridge undo-operation @($applied.operationId)
$now=Get-ItemProperty $key
if ($undo.conflicts -ne 1 -or $undo.ok -ne 2 -or $now.A -ne 99 -or $now.C -cne 'Other=7;Manual=1;' -or (Read-State).registry.Count -ne 1) { throw 'Перезаписана ручная правка или ошибка счётчиков' }
Write-Host 'PASS conflicts, composite DirectX, one operation'
