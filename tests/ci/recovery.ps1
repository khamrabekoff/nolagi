#Requires -Version 5.1
# Режим восстановления на одноразовой Windows: два обрыва запуска, возврат настроек и прошлой версии кнопками окна.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Только для одноразовой Windows в GitHub Actions.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$exe = Join-Path $repo 'dist\Nolagi.exe'
$inst = Join-Path $env:ProgramFiles 'Nolagi\Nolagi.exe'
$starts = Join-Path $env:LOCALAPPDATA 'Nolagi\starts.txt'
$title = 'Nolagi, восстановление'
$script:Fail = 0
function Check { param([string]$Name, [bool]$Ok, [string]$Info = '') if ($Ok) { Write-Host "PASS  $Name" } else { $script:Fail++; Write-Host "FAIL  $Name  $Info" } }
function Wait-For { param([scriptblock]$Test, [int]$Seconds = 60) for ($i = 0; $i -lt $Seconds * 2; $i++) { if (& $Test) { return $true }; Start-Sleep -Milliseconds 500 }; return $false }
function Stop-Nolagi { Get-Process Nolagi* -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1 }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -Namespace CI -Name Win -MemberDefinition '[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);'
$auto = [Windows.Automation.AutomationElement]
function Find-Named { param($Root, [string]$Name)
    if (-not $Root) { return $null }
    $Root.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition $auto::NameProperty, $Name)) }
function Find-Window { param([string]$Name, [int]$ProcessId)
    $c = New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition $auto::NameProperty, $Name), (New-Object Windows.Automation.PropertyCondition $auto::ProcessIdProperty, $ProcessId)
    $w = $auto::RootElement.FindFirst('Children', $c)
    if (-not $w) { $w = $auto::RootElement.FindFirst('Descendants', $c) }
    return $w }
function Push-Button { param($Root, [string]$Name)
    # именно кнопка: заголовок строки может называться так же
    $c = New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition $auto::NameProperty, $Name), (New-Object Windows.Automation.PropertyCondition $auto::ControlTypeProperty, ([Windows.Automation.ControlType]::Button))
    $b = $Root.FindFirst('Descendants', $c)
    if (-not $b) { return $false }
    # Invoke ждёт закрытия модального окна, поэтому нажимаем из другого потока
    $ps = [PowerShell]::Create(); [void]$ps.AddScript({ param($b) Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes; $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }).AddArgument($b)
    [void]$ps.BeginInvoke(); return $true }
function Confirm-Box { param([int]$ProcessId)
    if (-not (Wait-For { $script:box = Find-Window 'Nolagi' $ProcessId; [bool]$script:box } 20)) { return $false }
    # WM_COMMAND с IDOK: обычное нажатие неактивное окно может не принять
    [void][CI.Win]::PostMessage([IntPtr]$script:box.Current.NativeWindowHandle, 0x111, [IntPtr]1, [IntPtr]::Zero)
    return Wait-For { -not (Find-Window 'Nolagi' $ProcessId) } 20 }
function Show-State { param([int]$ProcessId)
    $w = Find-Window $title $ProcessId
    if ($w) { foreach ($x in $w.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)) { if ($x.Current.Name) { Write-Host "      окно: $($x.Current.Name)" } } }
    Get-ChildItem (Split-Path $starts) -Filter *.log -ErrorAction SilentlyContinue | ForEach-Object { Get-Content $_.FullName -Tail 8 -Encoding UTF8 | ForEach-Object { Write-Host "      журнал: $_" } } }
function Open-Recovery { param([string]$File, [string[]]$Arguments)
    $p = if ($Arguments) { Start-Process $File $Arguments -PassThru } else { Start-Process $File -PassThru }
    [void](Wait-For { [bool](Find-Window $title $p.Id) } 40)
    return $p }

Write-Host '===== два обрыва запуска'
Stop-Nolagi; Remove-Item $starts -Force -ErrorAction SilentlyContinue
foreach ($n in 1, 2) {
    $p = Start-Process $exe '/portable' -PassThru
    Check "запуск $n отмечен до готового окна" (Wait-For { (Test-Path $starts) -and (Get-Content $starts -Raw) -like "*|$n" } 30)
    Stop-Process -Id $p.Id -Force; Start-Sleep 1
}
$p = Open-Recovery $exe '/portable'
$w = Find-Window $title $p.Id
Check 'после двух обрывов открыто восстановление' ([bool]$w -and [bool](Find-Named $w 'Nolagi не смогла запуститься'))
Check 'проверка ПК не запускалась' (@(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($p.Id) AND Name = 'powershell.exe'").Count -eq 0)

Write-Host '===== вернуть настройки кнопкой'
$reg = 'HKCU:\Software\Nolagi-Recovery-' + [guid]::NewGuid().ToString('N')
[void](New-Item -Path $reg); [void](New-ItemProperty -LiteralPath $reg -Name Test -PropertyType DWord -Value 17)
& {
    foreach ($m in 'Common', 'Identity', 'Journal', 'Actions', 'Operations') { . (Join-Path $repo "app\obj\payload\engine\$m.ps1") }
    $script:PckitCurrentAct = 'recovery.test'
    $j = Read-PckitJournal
    Add-PckitRegTracked -Journal $j -Path $reg -Name Test -Value 42
    [void](Save-PckitJournal $j)
}
Check 'настройка изменена' ((Get-ItemProperty -LiteralPath $reg).Test -eq 42)
Check 'кнопка есть' (Push-Button $w 'Вернуть все настройки')
Check 'окно переспросило' (Confirm-Box $p.Id)
$back = Wait-For { (Get-ItemProperty -LiteralPath $reg).Test -eq 17 } 90
Check 'настройка вернулась' $back; if (-not $back) { Show-State $p.Id }
Remove-Item -LiteralPath $reg -Recurse -Force
Start-Sleep 2; Stop-Nolagi

Write-Host '===== обычный запуск обнуляет счёт'
Remove-Item $starts -Force -ErrorAction SilentlyContinue
[void](New-Item -ItemType Directory -Force (Split-Path $starts))
[IO.File]::WriteAllText((Join-Path (Split-Path $starts) 'client.json'), '{"id":"ci-recovery-0001","asked":true,"autoUpdate":false}')
$p = Start-Process $exe '/portable' -PassThru
Check 'счёт начат' (Wait-For { Test-Path $starts } 30)
Check 'готовое окно обнулило счёт' (Wait-For { -not (Test-Path $starts) } 150)
Stop-Nolagi

Write-Host '===== меню «Пуск» и прошлая версия'
$old = Join-Path $env:RUNNER_TEMP 'old'; [void](New-Item -ItemType Directory $old)
foreach ($d in 'app', 'data', 'engine') { Copy-Item (Join-Path $repo $d) $old -Recurse }
foreach ($f in 'CHANGELOG.md') { Copy-Item (Join-Path $repo $f) $old }
$src = Join-Path $old 'app\src\App.cs'; $text = [IO.File]::ReadAllText($src)
$current = [regex]::Match($text, 'Version = "([\d.]+)"').Groups[1].Value
[IO.File]::WriteAllText($src, ($text -replace 'Version = "[\d.]+"', 'Version = "3.0.9"'), (New-Object Text.UTF8Encoding $true))
powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $old 'app\build.ps1') | Out-Host
$copy = Join-Path $env:TEMP 'Nolagi.exe'; Copy-Item $exe $copy -Force
[IO.File]::WriteAllText($starts, "$current|2")
Start-Process $copy '/tray'
$lnk = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Nolagi, восстановление.lnk'
Check 'в меню «Пуск» есть восстановление' (Wait-For { Test-Path -LiteralPath $lnk } 60)
$plain = Join-Path $env:RUNNER_TEMP 'check.lnk'; Copy-Item -LiteralPath $lnk $plain -ErrorAction SilentlyContinue   # WScript.Shell здесь не читает русские имена
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($plain)
Check 'ярлык ведёт в установленную программу' ($s.TargetPath -eq $inst -and $s.Arguments -eq '/recovery') "$($s.TargetPath) $($s.Arguments)"
Check 'при входе в Windows после двух сбоев работает как обычно' (Wait-For { -not (Test-Path $starts) } 150)
Stop-Nolagi
Copy-Item (Join-Path $old 'dist\Nolagi.exe') "$inst.previous" -Force
[IO.File]::WriteAllText("$inst.previous.sha256", (Get-FileHash "$inst.previous").Hash.ToLowerInvariant())
$p = Open-Recovery $inst '/recovery'
$w = Find-Window $title $p.Id
Check 'открыто из меню' ([bool]$w -and [bool](Find-Named $w 'Восстановление Nolagi'))
Check 'предложена прошлая версия' (Push-Button $w 'Вернуть прошлую версию')
$asked = Confirm-Box $p.Id; Check 'окно переспросило' $asked; if (-not $asked) { Show-State $p.Id }
Check "версия $current -> 3.0.9" (Wait-For { try { [Diagnostics.FileVersionInfo]::GetVersionInfo($inst).FileVersion -like '3.0.9*' } catch { $false } } 90) ([Diagnostics.FileVersionInfo]::GetVersionInfo($inst).FileVersion)
Check 'журнал на месте' (Test-Path (Join-Path $env:ProgramData 'pckit\undo.json'))
Stop-Nolagi
Start-Process $inst '/uninstall', '/quiet' -Wait
Check 'удаление убирает ярлык восстановления' (Wait-For { -not (Test-Path -LiteralPath $lnk) } 30)
if ($script:Fail) { Write-Host "Не прошло: $script:Fail"; exit 1 }
Write-Host 'Режим восстановления работает'
