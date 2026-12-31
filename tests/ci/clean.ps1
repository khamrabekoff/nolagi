#Requires -Version 5.1
# Только одноразовая Windows GitHub Actions. Работаем в своей папке и не вызываем pnputil.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or -not $env:RUNNER_TEMP) { throw 'Только для GitHub Actions' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repo 'engine\Common.ps1')
. (Join-Path $repo 'engine\Clean.ps1')
function Assert-CleanTest($Ok, $Reason) { if (-not $Ok) { throw $Reason } }
$box = Join-Path $env:RUNNER_TEMP ('NolagiClean-' + [guid]::NewGuid().ToString('N'))
$standard = Join-Path $box 'Local\Temp'
$custom = Join-Path $box 'Работа [1]'
$protected = Join-Path $custom 'important.txt'
[void][IO.Directory]::CreateDirectory($custom)
[void][IO.Directory]::CreateDirectory((Join-Path $standard 'sub'))
[IO.File]::WriteAllBytes($protected, [byte[]]::new(1MB))
$old = [datetime]::UtcNow.AddDays(-3)
[IO.File]::SetCreationTimeUtc($protected, $old)
[IO.File]::SetLastWriteTimeUtc($protected, $old)
# На раннере TEMP записан коротким именем (RUNNER~1): это стандартная папка, а не перенесённая.
$own = Get-PckitCleanTargets | Where-Object Id -eq 'temp.user'
Assert-CleanTest ($own.Kind -eq 'dir') ('Обычный Temp должен быть доступен для очистки: ' + $env:TEMP)
$env:TEMP = $custom
$target = Get-PckitCleanTargets | Where-Object Id -eq 'temp.user'
Assert-CleanTest ($target.Kind -eq 'info') 'Нестандартный Temp должен быть только для просмотра'
$preview = Get-PckitCleanSize $target
Assert-CleanTest ($preview.SizeMb -eq 1 -and !$preview.Token -and $preview.Where -eq $custom) 'Для перенесённого Temp нужны путь и размер'
$target.Kind = 'dir'
$r = Invoke-PckitClean -Targets @($target) -Run
Assert-CleanTest ($r.Results[0].Status -ne 'ok' -and [IO.File]::Exists($protected)) 'Движок повторно проверяет Temp'
Assert-CleanTest ((Get-PckitStandardTempPath 'temp.user') -eq [IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'), 'Temp')) 'Пользовательский Temp не зависит от TEMP'
Assert-CleanTest ((Get-PckitStandardTempPath 'temp.windows') -eq [IO.Path]::Combine([Environment]::GetFolderPath('Windows'), 'Temp')) 'Системный Temp не зависит от TEMP'

# Подменяем только корень, оба вида Temp обязаны фильтровать возраст по одним и тем же правилам.
function Get-PckitStandardTempPath([string]$Id) { return $standard }
$env:TEMP = $standard
foreach ($id in 'temp.user','temp.windows') {
    $target = [pscustomobject]@{ Id = $id; Kind = 'dir'; Paths = @($standard); Patterns = @() }
    $files = @('old','new','copied','edited','readonly')
    foreach ($name in $files) {
        $file = Join-Path $standard "sub\$id-$name"
        [IO.File]::WriteAllText($file, 'test')
        if ($name -notin 'new','copied') { [IO.File]::SetCreationTimeUtc($file, $old) }
        if ($name -notin 'new','edited') { [IO.File]::SetLastWriteTimeUtc($file, $old) }
        if ($name -eq 'readonly') { [IO.File]::SetAttributes($file, [IO.FileAttributes]::ReadOnly) }
    }
    $preview = Get-PckitCleanSize $target
    Assert-CleanTest ($preview.Files -eq 1 -and $preview.Token) "$id учитывает только старые файлы"
    $r = Invoke-PckitClean -Targets @($target) -Run -PreviewToken $preview.Token
    Assert-CleanTest ($r.Results[0].Deleted -eq 1) "Должен удалиться один файл $id"
    foreach ($name in $files) {
        $file = Join-Path $standard "sub\$id-$name"
        Assert-CleanTest ([IO.File]::Exists($file) -eq ($name -ne 'old')) "Неверный итог $id $name"
    }
}
$link = Join-Path $standard 'link'
# Windows PowerShell 5.1 treats [1] in New-Item -Target as a wildcard.
$junctionTarget = Join-Path $box 'junction-target'
[void][IO.Directory]::CreateDirectory($junctionTarget)
New-Item -ItemType Junction -Path $link -Target $junctionTarget | Out-Null
$inside = Join-Path $junctionTarget 'nested'
[void][IO.Directory]::CreateDirectory($inside)
[IO.File]::WriteAllText((Join-Path $inside 'x'), 'keep')
foreach ($rootPath in @($link, (Join-Path $link 'nested'))) {
    foreach ($kind in 'dir','files') {
        $t = [pscustomobject]@{ Id = 't.cache'; Kind = $kind; Paths = @($rootPath); Patterns = @('*') }
        Assert-CleanTest (!(Get-PckitCleanSize $t).Token) "Нельзя выбирать ссылку или путь под ней $rootPath"
        $r = Invoke-PckitClean -Targets @($t) -Run
        Assert-CleanTest ($r.Results[0].Status -ne 'ok') 'Переход по ссылке'
    }
}
$stale = [pscustomobject]@{ Id = 't.cache'; Kind = 'dir'; Paths = @($standard); Patterns = @() }
Start-Sleep -Milliseconds 100
$preview = Get-PckitCleanSize $stale
Start-Sleep -Milliseconds 100
Assert-CleanTest ($preview.Token -match '^[0-9a-f]{64}-\d{18}$') 'Получен отпечаток просмотра'
$r = Invoke-PckitClean -Targets @($stale) -Run -PreviewToken ''
Assert-CleanTest ($r.Results[0].Status -ne 'ok') 'Пустое подтверждение не принимается'
$extra = Join-Path $standard 'extra'
[IO.File]::WriteAllText($extra, 'added after review')
$touched = @(Get-ChildItem -LiteralPath $standard -Recurse -File | Where-Object { $_.Name -like '*-edited' })[0].FullName
[IO.File]::WriteAllText($touched, 'changed after review')
$later = $preview.Token.Substring(0, 65) + [datetime]::UtcNow.AddMinutes(-1).Ticks
$r = Invoke-PckitClean -Targets @($stale) -Run -PreviewToken $later
Assert-CleanTest ($r.Results[0].Status -eq 'fail' -and [IO.File]::Exists($touched)) 'Время просмотра нельзя подменить'
$moved = [pscustomobject]@{ Id = 't.cache'; Kind = 'dir'; Paths = @($custom); Patterns = @() }
$r = Invoke-PckitClean -Targets @($moved) -Run -PreviewToken $preview.Token
Assert-CleanTest ($r.Results[0].Status -eq 'fail' -and [IO.File]::Exists($protected)) 'Подтверждение одной папки не подходит другой'
$r = Invoke-PckitClean -Targets @($stale) -Run -PreviewToken $preview.Token
Assert-CleanTest ($r.Results[0].Status -eq 'ok' -and $r.Results[0].Deleted -gt 0) 'Новый файл в кэше не мешает удалить остальное'
Assert-CleanTest ([IO.File]::Exists($extra) -and [IO.File]::Exists($touched)) 'Появившееся и изменённое после просмотра осталось'
Assert-CleanTest ([IO.File]::Exists($protected) -and [IO.File]::Exists((Join-Path $inside 'x')) -and [IO.Directory]::Exists($link)) 'Ссылка, её цель и вложенные файлы должны остаться'

# Проверяем весь путь от clean-list через ids.json до clean. Изолированный каталог
# видит только подготовленные копии, а не папки программ или реальный DriverStore.
$testRoot = Join-Path $box 'fixture'
$modules = Join-Path $testRoot 'engine'
[void][IO.Directory]::CreateDirectory($modules)
foreach ($file in 'Common','Identity','Work','Clean') { Copy-Item -LiteralPath (Join-Path $repo "engine\$file.ps1") -Destination $modules }
Copy-Item -LiteralPath (Join-Path $repo 'app\src\SessionOwner.cs') -Destination $modules
$env:NOLAGI_TEST_TEMP = $custom
$env:NOLAGI_TEST_CACHE = Join-Path $testRoot 'cache'
[void][IO.Directory]::CreateDirectory($env:NOLAGI_TEST_CACHE)
$sample = Join-Path $env:NOLAGI_TEST_CACHE 'cache.bin'
[IO.File]::WriteAllBytes($sample, [byte[]]::new(1MB))
Start-Sleep -Milliseconds 100   # файл должен быть старше просмотра
$fixture = @'
function Read-PckitJournal { @{} }
function Get-PckitCleanTargets {
    [pscustomobject]@{ Id='temp.user'; Kind='info'; Paths=@($env:NOLAGI_TEST_TEMP); Title='Temp' }
    [pscustomobject]@{ Id='chrome.cache'; Kind='dir'; Paths=@($env:NOLAGI_TEST_CACHE); Title='Кэш'; Group='Браузеры'; Risk='low' }
}
'@
Add-Content -LiteralPath (Join-Path $modules 'Clean.ps1') -Value $fixture -Encoding UTF8
$bridge = Join-Path $repo 'app\bridge.ps1'
function Invoke-CleanBridge([string]$Command, [string]$File) {
    $arguments = @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$bridge,'-Root',$testRoot,'-Cmd',$Command)
    if ($File) { $arguments += '-IdsFile',$File }
    $shell = Join-Path $PSHOME 'powershell.exe'
    $saved = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $lines = @(Invoke-PckitNative -WithErrors { & $shell @arguments })
    } finally { [Console]::OutputEncoding = $saved }
    if ($LASTEXITCODE) { throw ($lines -join ' ') }
    return @($lines | Where-Object { $_ -like '{*' } | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object t -eq 'result')[0]
}
$view = Invoke-CleanBridge 'clean-list'
$info = $view.items | Where-Object id -eq 'temp.user'
$cache = $view.items | Where-Object id -eq 'chrome.cache'
Assert-CleanTest ($info.readOnly -and !$info.token -and $info.where -eq $custom) 'Неверные поля Temp в окне'
Assert-CleanTest ($cache.suggested -and $cache.token -and $cache.sizeMb -eq 1) 'Отсутствуют поля кэша'
$ids = Join-Path $testRoot 'ids.json'
[IO.File]::WriteAllText($ids, (ConvertTo-Json -InputObject @("chrome.cache:$($cache.token)") -Compress))
$result = Invoke-CleanBridge 'clean' $ids
Assert-CleanTest ($result.freedMb -eq 1 -and ![IO.File]::Exists($sample) -and [IO.File]::Exists($protected)) 'Очистка из окна пропустила кэш или затронула нестандартную папку'
Write-Host 'PASS: подтверждение списка через bridge'

# Для драйверов подтверждаются конкретные пакеты и версии. Настоящая утилита не запускается.
$script:driver = [pscustomobject]@{ Published = 'oem76.inf'; Inf = 'video.inf'; Title = 'Example (Display)'; Version = '1.2'; Newest = '1.3'; Folder = 'C:\Example'; SizeMb = 42 }
function Get-PckitOldDrivers { return $script:driver }
$script:nativeCalls = 0
function Invoke-PckitNative { $script:nativeCalls++; throw 'Попытка удаления пакета' }
$drivers = [pscustomobject]@{ Id = 'drivers.old'; Kind = 'drivers'; Paths = @() }
$preview = Get-PckitCleanSize $drivers
foreach ($field in 'oem76.inf','video.inf','Example (Display)','1.2','42','C:\Example') {
    Assert-CleanTest ($preview.Where.Contains($field)) "В списке драйверов нет $field"
}
$script:driver.Version = '1.1'
$r = Invoke-PckitClean -Targets @($drivers) -Run -PreviewToken $preview.Token
Assert-CleanTest ($r.Results[0].Status -ne 'ok' -and $script:nativeCalls -eq 0) 'Изменённый пакет нельзя удалять'
$r = Invoke-PckitClean -Targets @($drivers) -Run
Assert-CleanTest ($r.Results[0].Status -ne 'ok' -and $script:nativeCalls -eq 0) 'Необходимо подтверждение списка'
Write-Host 'PASS: Temp, ссылки, повторная проверка списка, старые драйверы'
