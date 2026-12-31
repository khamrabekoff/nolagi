#Requires -Version 5.1
# Both directions, using the archived implementation itself. Only a private test value is changed.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Только для одноразовой Windows в GitHub Actions.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$old = Join-Path $repo 'previous\engine'
$new = Join-Path $repo 'app\obj\payload\engine'
$reg = 'HKCU:\Software\Nolagi-Compatibility-' + [guid]::NewGuid().ToString('N')
$state = Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($state)
[void](New-Item -Path $reg)
foreach ($pair in @(@($old,$new),@($new,$old))) {
    $writer,$reader = $pair
    [void](New-ItemProperty -LiteralPath $reg -Name Test -PropertyType DWord -Value 17 -Force)
    & {
        foreach ($p in 'Common','Identity','Journal','Actions','Operations') {
            $mod = Join-Path $writer "$p.ps1"
            if (Test-Path -LiteralPath $mod) { . $mod }
        }
        $script:PckitStateRoot = $state
        $script:PckitCurrentAct = 'retired.compat'
        $j = New-PckitJournal
        Add-PckitRegTracked -Journal $j -Path $reg -Name Test -Value 42
        [void](Save-PckitJournal $j)
        if ($writer -eq $new -and !$j.registry[0].ownerSid) { throw 'Новая запись без SID' }
    }
    if ((Get-ItemProperty -LiteralPath $reg).Test -ne 42) { throw 'Применение не состоялось' }
    & {
        foreach ($p in 'Common','Identity','Journal','Actions','Operations') {
            $mod = Join-Path $reader "$p.ps1"
            if (Test-Path -LiteralPath $mod) { . $mod }
        }
        $script:PckitStateRoot = $state
        $j = Read-PckitJournal
        if ($j.registry.Count -ne 1 -or $j.registry[0].value -ne 17) { throw 'Журнал не прочитан' }
        $options = @{}
        if ($reader -eq $new) {
            $r = Restore-PckitJournal -Journal $j -Run -ActionId 'retired.compat'
            if ($r.Ok -or (Get-ItemProperty -LiteralPath $reg).Test -ne 42) { throw 'Отсутствует подтверждение старого журнала' }
            $j = Read-PckitJournal
            $options.ConfirmLegacy = $true
        }
        $r = Restore-PckitJournal -Journal $j -Run -ActionId 'retired.compat' @options
        if ($r.Ok -ne 1 -or $r.Failed -or (Get-ItemProperty -LiteralPath $reg).Test -ne 17) { throw "Не удалось вернуть настройку без каталога $($r.Items | ConvertTo-Json)" }
        if (Get-PckitJournalCount (Read-PckitJournal)) { throw 'Успешный возврат не зафиксирован' }
    }
    Write-Host "PASS $writer -> $reader"
}