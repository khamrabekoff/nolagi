#Requires -Version 5.1
# Изолированная проверка сравнения значений. Нет записей в реестр или файлов состояния.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
. "$repo\engine\Journal.ps1"
. "$repo\engine\Actions.ps1"
function Get-PckitRegValueInfo { [pscustomobject]@{ Existed=$true; Type='String'; Value=$script:actual } }
$actual = 'MySetting=3;GpuPreference=2;Other=5;'
$e = [pscustomobject]@{ path='unused'; name='unused'; existed=$true; type='String'; value='MySetting=1;GpuPreference=1;'; field='GpuPreference'; expected='MySetting=1;GpuPreference=2;'; expectedType='String'; expectedExists=$true }
if ((Get-PckitEntryState registry $e).Status -ne 'ok') { throw 'Изменение чужого поля блокирует возврат нашего' }
if ((Get-PckitRestoredText -Entry $e -Text $actual) -cne 'MySetting=3;GpuPreference=1;Other=5;') { throw 'Возврат затирает чужое поле' }
$e.value = 'Old=1;'
if ((Get-PckitRestoredText -Entry $e -Text $actual) -cne 'MySetting=3;Other=5;') { throw 'Удаление своего поля меняет чужое' }
$actual = 'MySetting=3;GpuPreference=0;Other=5;'
if ((Get-PckitEntryState registry $e).Status -ne 'conflict') { throw 'Ручная правка не распознана' }
$e.field = ''
$actual = $e.expected.ToLowerInvariant()
if ((Get-PckitEntryState registry $e).Status -ne 'conflict') { throw 'Сравнение строк игнорирует регистр' }
$script:actual = [byte[]]@(1,2)
function Get-PckitRegValueInfo { [pscustomobject]@{ Existed=$true; Type='Binary'; Value=$script:actual } }
$e.expected = @(1,2); $e.expectedType = 'Binary'
if ((Get-PckitEntryState registry $e).Status -ne 'ok') { throw 'Бинарное значение сравнивается с учётом типа массива' }
$actual = [byte[]]@(1,3)
if ((Get-PckitEntryState registry $e).Status -ne 'conflict') { throw 'Не распознано изменение двоичного значения' }
Write-Host 'PASS conflict checks'
