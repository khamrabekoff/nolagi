#Requires -Version 5.1
# Привязываем всю операцию к автору, в том числе её общие шаги. Так второй
# пользователь не может ни вернуть её частично, ни потерять её в общем журнале.
function Get-PckitOwnerSid {
    if ($env:OS -ne 'Windows_NT' -and [Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
        # Переносимые тесты движка в PowerShell 7. Сам клиент работает исключительно в Windows.
        return ('portable:' + [Environment]::UserName)
    }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        if (-not $identity.User) { throw 'Не удалось определить владельца настроек.' }
        return $identity.User.Value
    } finally { $identity.Dispose() }
}

function Assert-PckitOwnerSession {
    if (-not ('Pckit.SessionOwner' -as [type])) {
        $source = Join-Path $PSScriptRoot 'SessionOwner.cs'
        if (-not (Test-Path -LiteralPath $source)) { $source = Join-Path (Split-Path $PSScriptRoot) 'app\src\SessionOwner.cs' }
        Add-Type -TypeDefinition ([IO.File]::ReadAllText($source, [Text.Encoding]::UTF8)) -ErrorAction Stop
    }
    if (-not [Pckit.SessionOwner]::Allowed) { throw [Pckit.SessionOwner]::Reason }
    if ([Pckit.SessionOwner]::Sid -ne (Get-PckitOwnerSid)) { throw 'Сменился пользователь Windows. Откройте Nolagi заново.' }
}

function Test-PckitLegacyEntry {
    param($Entry)
    if (-not $Entry) { return $false }
    if ($Entry -is [Collections.IDictionary]) { return -not $Entry.Contains('ownerSid') }
    return $null -eq $Entry.PSObject.Properties['ownerSid']
}

function Test-PckitVisibleEntry {
    param($Entry)
    if (-not $Entry) { return $false }
    if (Test-PckitLegacyEntry $Entry) { return $true }
    return $Entry.ownerSid -is [string] -and $Entry.ownerSid -eq (Get-PckitOwnerSid)
}

function Test-PckitRestorableEntry {
    param($Entry)
    if (Test-PckitLegacyEntry $Entry) { return [bool]$script:PckitConfirmLegacy }
    return Test-PckitVisibleEntry $Entry
}

function Get-PckitFirstVisibleDate {
    param($Journal)
    $date = ''
    foreach ($kind in $script:PckitJournalKinds) {
        foreach ($entry in $Journal.$kind) {
            if ((Test-PckitVisibleEntry $entry) -and $entry.at -and (!$date -or [string]$entry.at -lt $date)) { $date = [string]$entry.at }
        }
    }
    return $date
}
