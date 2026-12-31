#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path $PSScriptRoot) 'app\src'
$code = (Get-ChildItem $src -Filter *.cs | ForEach-Object { [IO.File]::ReadAllText($_.FullName) }) -join [Environment]::NewLine
foreach ($item in 'undo-operation','-ConfirmLegacy','"resume"','"conflicts"','"skipped"','"pending"','"history"') {
    if (!$code.Contains($item)) { throw "Нет действия или статуса в окне журнала $item" }
}
