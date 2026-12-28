#Requires -Version 5.1
# В exe попадает только нужный движок. Проверяет, что мосту хватает этих файлов и что лишнего внутри нет.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$build = [IO.File]::ReadAllText((Join-Path $root 'app\build.ps1'))
$m = [regex]::Match($build, '(?m)^\$engineFiles = (.+)$')
if (-not $m.Success) { throw 'в build.ps1 нет списка engineFiles' }
$shipped = @([regex]::Matches($m.Groups[1].Value, "'([^']+)'") | ForEach-Object { $_.Groups[1].Value })
$where = @{}; $body = @{}
foreach ($f in Get-ChildItem (Join-Path $root 'engine') -Filter *.ps1) {
    $ast = [Management.Automation.Language.Parser]::ParseFile($f.FullName, [ref]$null, [ref]$null)
    foreach ($fn in $ast.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] }, $true)) {
        if (-not $where[$fn.Name]) { $where[$fn.Name] = @() }
        $where[$fn.Name] += $f.BaseName; $body[$fn.Name] = $fn.Extent.Text
    }
}
$seen = @{}; $queue = New-Object System.Collections.Queue; $missing = @()
$scan = { param($text) foreach ($x in [regex]::Matches($text, '[A-Za-z]+-[A-Za-z0-9]+')) { if ($where[$x.Value] -and -not $seen[$x.Value]) { $seen[$x.Value] = 1; $queue.Enqueue($x.Value) } } }
& $scan ([IO.File]::ReadAllText((Join-Path $root 'app\bridge.ps1')))
while ($queue.Count) { $n = $queue.Dequeue(); if (-not @($where[$n] | Where-Object { $shipped -contains $_ }).Count) { $missing += "$n ($($where[$n] -join ', '))" }; & $scan $body[$n] }
if ($missing.Count) { throw ('Мосту нужны функции, которых нет в exe: ' + ($missing -join '; ')) }
foreach ($bad in 'Packer', 'Applier', 'Catalog', 'Planner') { if ($shipped -contains $bad) { throw "$bad не должен попадать в exe" } }
$risky = @($shipped | Where-Object { [IO.File]::ReadAllText((Join-Path $root "engine\$_.ps1")) -match 'key=clear' })
if ($risky.Count) { throw 'в exe попал экспорт паролей Wi-Fi' }
# у каждой версии есть раздел в CHANGELOG.md: его текст программа показывает после обновления
$version = [regex]::Match([IO.File]::ReadAllText((Join-Path $root 'app\src\App.cs')), 'const string Version = "([^"]+)"').Groups[1].Value
if ([IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md')) -notmatch "(?m)^## $([regex]::Escape($version))( |\r|$)") { throw "В CHANGELOG.md нет раздела $version" }
Write-Host ("Payload OK: файлов {0}, функций моста {1}" -f $shipped.Count, $seen.Count)
