#Requires -Version 5.1
# Подписывает Nolagi.exe перед публикацией. Программа ставит обновление, только если подпись сходится с открытым ключом
# (UpdateSignature в app\src\Core.cs). Закрытый ключ — server\SIGNING-KEY.xml рядом с репозиторием: в git и на сервер он не попадает.
# Потеряете ключ — автообновление у пользователей остановится: держите копию в надёжном месте.
#   powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1            # подписать dist\Nolagi.exe
param([string]$Exe = '', [string]$KeyFile = '')
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Exe) { $Exe = Join-Path $repo 'dist\Nolagi.exe' }
if (-not $KeyFile) {
    $up = Split-Path -Parent $repo
    $KeyFile = @((Join-Path $up 'server\SIGNING-KEY.xml'), (Join-Path (Split-Path -Parent $up) 'server\SIGNING-KEY.xml')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $KeyFile) { throw 'Не найден server\SIGNING-KEY.xml. Укажите путь: -KeyFile' }
}
$version = (Get-Item -LiteralPath $Exe).VersionInfo.FileVersion
if (-not $version) { throw 'В файле нет номера версии' }
$sha = (Get-FileHash -LiteralPath $Exe -Algorithm SHA256).Hash.ToLowerInvariant()
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$rsa.PersistKeyInCsp = $false
try {
    $rsa.FromXmlString([IO.File]::ReadAllText($KeyFile))
    if ($rsa.PublicOnly) { throw 'В файле только открытый ключ' }
    $sig = [Convert]::ToBase64String($rsa.SignData([Text.Encoding]::UTF8.GetBytes("nolagi-update|$version|$sha"), 'SHA256'))
} finally { $rsa.Dispose() }
[pscustomobject]@{ Version = $version; Sha256 = $sha; Signature = $sig }
