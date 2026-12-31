#Requires -Version 5.1
# Два настоящих профиля Windows с одинаковыми именами параметров в HKCU.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Только для одноразовой Windows в GitHub Actions.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$payload = Join-Path $repo 'app\obj\payload'
$dir = Join-Path $env:PUBLIC ('Nolagi-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $dir
$acl = Get-Acl -LiteralPath $dir
$otherName = 'Nolagi' + [guid]::NewGuid().ToString('N').Substring(0,8)
$password = ConvertTo-SecureString ('A!2' + [guid]::NewGuid().ToString('N')) -AsPlainText -Force
$other = New-LocalUser -Name $otherName -Password $password
$group = Get-LocalGroup -SID 'S-1-5-32-545'
if (!(Get-LocalGroupMember -Group $group | Where-Object { $_.SID -eq $other.SID })) { Add-LocalGroupMember -Group $group -Member $other }
$cred = New-Object System.Management.Automation.PSCredential("$env:COMPUTERNAME\$otherName", $password)
$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($other.SID, 'Modify', 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
Set-Acl -LiteralPath $dir -AclObject $acl
Copy-Item -LiteralPath "$payload\engine" -Destination $dir -Recurse
$scriptBody = @'
param($mode)
$ErrorActionPreference='Stop'
try {
    foreach ($f in Get-ChildItem "$PSScriptRoot\engine" -Filter *.ps1) { . $f.FullName }
    $script:PckitStateRoot = $PSScriptRoot
    $key = 'HKCU:\Software\NolagiTest'
    if ($mode -eq 'write') {
        $null = New-Item -Path $key -Force
        New-ItemProperty -Path $key -Name flag -Value 11 -PropertyType DWord | Out-Null
        $journal = New-PckitJournal
        $script:PckitCurrentAct = 'fixture.child'
        Add-PckitRegTracked -Journal $journal -Path $key -Name flag -Value 22
        [void](Save-PckitJournal -Journal $journal)
        if ($journal.registry[0].ownerSid -ne (Get-PckitOwnerSid)) { throw 'Не записан SID второго пользователя' }
        $mismatch = $false
        try { Assert-PckitOwnerSession } catch { $mismatch = $true }
        if (-not $mismatch) { throw 'Чужой пользователь получил доступ к интерактивному сеансу' }
    }
    else {
        if ((Get-ItemProperty -Path $key).flag -ne 22) { throw 'Изменён чужой профиль' }
        $r = Restore-PckitJournal -Journal (Read-PckitJournal) -Run
        if ((Get-ItemProperty -Path $key).flag -ne 11) { throw 'Не возвращено собственное значение' }
    }
    [IO.File]::WriteAllText("$PSScriptRoot\$mode.txt", 'PASS')
} catch { [IO.File]::WriteAllText("$PSScriptRoot\$mode.txt", ($_ | Out-String)); exit 1 }
'@
$childFile = Join-Path $dir 'child.ps1'
[IO.File]::WriteAllText($childFile,$scriptBody,[Text.UTF8Encoding]::new($true))
function Invoke-OtherAccount([string]$Mode) {
    $p = Start-Process -FilePath "$PSHOME\powershell.exe" -ArgumentList ('-NoProfile -NonInteractive -File "' + $childFile + '" ' + $Mode) -WorkingDirectory $dir -Credential $cred -LoadUserProfile -PassThru
    if (!$p.WaitForExit(60000)) { throw 'Второй профиль не отвечает' }
    $result = [IO.File]::ReadAllText("$dir\$Mode.txt")
    # код выхода процесса другого пользователя прочитать можно не всегда; итог всё равно пишет сам дочерний скрипт
    if ($result -ne 'PASS') { throw "Второй профиль, $Mode, $result" }
}
foreach ($f in Get-ChildItem "$payload\engine" -Filter *.ps1) { . $f.FullName }
Assert-PckitOwnerSession
$script:PckitStateRoot = $dir
$script:PckitConfirmLegacy = $false
Invoke-OtherAccount write
$key = 'HKCU:\Software\NolagiTest'
$null = New-Item -Path $key -Force
New-ItemProperty -Path $key -Name flag -Value 33 -PropertyType DWord | Out-Null
$journal = Read-PckitJournal
if ($journal.registry[0].ownerSid -ne $other.SID.Value -or (Test-PckitVisibleEntry $journal.registry[0])) { throw 'В истории видна запись другого пользователя' }
$script:PckitCurrentAct = 'fixture.adult'
Add-PckitRegTracked -Journal $journal -Path $key -Name flag -Value 44
[void](Save-PckitJournal -Journal $journal)
$null = Restore-PckitJournal -Journal (Read-PckitJournal) -Run
if ((Get-ItemProperty -Path $key).flag -ne 33) { throw 'Откат перенёс чужое значение в текущий профиль' }
$left = Read-PckitJournal
if ($left.registry.Count -ne 1 -or $left.registry[0].ownerSid -ne $other.SID.Value) { throw 'Откат удалил чужую запись' }
Invoke-OtherAccount undo
if ((Read-PckitJournal).registry.Count -ne 0) { throw 'Осталась запись после возврата обоими владельцами' }
Write-Host 'PASS  Два пользователя, отдельные HKCU, согласие в интерактивном сеансе и возврат по владельцу'
