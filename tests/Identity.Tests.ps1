#Requires -Version 5.1
# Только синтетические записи, без обращения к журналу на диске.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = [IO.File]::ReadAllText("$root\app\src\App.cs")
if ($src.IndexOf('SessionOwner.Allowed') -lt 0 -or $src.IndexOf('SessionOwner.Allowed') -gt $src.IndexOf('Install.EnsureInstalled(args)')) {
    throw 'Чужая учётная запись допускается до установки и окна'
}
$bridge = [IO.File]::ReadAllText("$root\app\bridge.ps1")
if ($bridge.IndexOf('Assert-PckitOwnerSession') -lt 0 -or $bridge.IndexOf('Assert-PckitOwnerSession') -gt $bridge.IndexOf('switch ($Cmd)')) {
    throw 'Нет проверки сеанса в мосте'
}
$auto = [IO.File]::ReadAllText("$root\app\src\GameModeEngine.cs")
if ($auto.Contains('const string TaskName = "Nolagi"') -or !$auto.Contains('SessionOwner.Sid')) { throw 'Одна общая задача автозапуска для всех' }
. "$root\engine\Identity.ps1"
$script:PckitConfirmLegacy = $false
$own = [pscustomobject]@{ownerSid=(Get-PckitOwnerSid);act='mine'}
$foreign = [pscustomobject]@{ownerSid='S-1-5-21-1-2-3-24577';act='other'}
$missing = [pscustomobject]@{act='old'}
$broken = [pscustomobject]@{ownerSid='';act='broken'}
if (!(Test-PckitRestorableEntry $own) -or !(Test-PckitVisibleEntry $own)) { throw 'Свою запись не видно' }
if ((Test-PckitVisibleEntry $foreign) -or (Test-PckitRestorableEntry $foreign)) { throw 'Доступ к чужой записи' }
if (!(Test-PckitVisibleEntry $missing) -or !(Test-PckitLegacyEntry $missing) -or (Test-PckitRestorableEntry $missing)) { throw 'Нет согласия на старую запись' }
$script:PckitConfirmLegacy = $true
if (!(Test-PckitRestorableEntry $missing) -or (Test-PckitRestorableEntry $foreign) -or (Test-PckitRestorableEntry $broken)) { throw 'Неверный охват согласия' }
$script:PckitConfirmLegacy = $false
$nv = [IO.File]::ReadAllText("$root\engine\Nvidia.ps1")
if (!$nv.Contains('-Expected $target') -or !$nv.Contains('Test-PckitVisibleEntry')) { throw 'Дедупликация NVIDIA смешивает пользователей' }
Write-Host 'PASS  Владелец и подтверждение старых записей'
