#Requires -Version 5.1
# Проверяет контракт окна и моста, не запуская реальную очистку.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bridge = [IO.File]::ReadAllText((Join-Path $root 'app\bridge.ps1'))
$app = [IO.File]::ReadAllText((Join-Path $root 'app\src\Computer.cs'))
$fail = @()
function Check([bool]$ok, [string]$why) { if (-not $ok) { Write-Host "FAIL $why"; $script:fail += $why } }
Check ($bridge -match 'where\s*=\s*\[string\]\$s\.Where' -and $bridge -match 'token\s*=\s*\[string\]\$s\.Token') 'Мост передаёт пути и список'
Check ($bridge -match 'Invoke-PckitClean [^\n]*-PreviewToken') 'Список перепроверяется в момент удаления'
Check ($app -match 'if \(!Ask\("Удалить выбранное\?' -and $app -match 'Вернуть нельзя' -and $app -notmatch 'careful\.Count > 0 && !Ask') 'Подтверждение даже кэшей'
Check ($app -match 'J.S\(x, "where"\)' -and $app -match 'J.S\(x, "token"\)') 'Окно получает полный список из моста'
Check ($app -match 'if \(canDelete\)') 'Нет галочки у нестандартного Temp'
. (Join-Path $root 'engine\Common.ps1')
. (Join-Path $root 'engine\Clean.ps1')
$fixture = Join-Path $PSScriptRoot 'ci'
$example = [pscustomobject]@{ Id='temp.user'; Kind='info'; Paths=@($fixture) }
$other = [pscustomobject]@{ Id='other'; Kind='dir'; Paths=@($fixture); Patterns=@() }
$parent = [pscustomobject]@{ Id='parent'; Kind='dir'; Paths=@($PSScriptRoot); Patterns=@() }
foreach ($candidate in $other, $parent) {
    $remaining = @(Remove-PckitCleanDuplicates -Targets @($example,$candidate))
    Check ($remaining.Count -eq 1 -and $remaining[0].Id -eq 'temp.user') 'Другой пункт очистки не обходит запрет удаления из перенесённого Temp'
}

# TEMP с коротким именем (C:\Users\RUNNER~1\...) — та же папка, а «..» и хвостовая точка — по-прежнему отказ.
$short = (New-Object -ComObject Scripting.FileSystemObject).GetFolder($env:ProgramFiles).ShortPath
if ($short -match '~\d') {
    Check (Test-PckitCleanDirectory $short) 'Короткое имя папки не считается чужим путём'
    Check ((Get-PckitLongPath $short) -eq $env:ProgramFiles) 'Короткое имя разворачивается в полное'
    foreach ($bad in "$short\..\Windows", "$short.", "$short ") { Check (-not (Test-PckitCleanDirectory $bad)) "Отказ: $bad" }
}

function Get-CimInstance { throw 'WMI unavailable' }
Check ($null -eq (Get-PckitDriversInUse)) 'Если не удалось прочитать используемые драйверы, список неизвестен'
if ($fail.Count) { throw ($fail -join ', ') }
