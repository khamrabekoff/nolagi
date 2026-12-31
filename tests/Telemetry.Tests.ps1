# Compile the real client without the production key or any network requests.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$root = Join-Path ([IO.Path]::GetTempPath()) ("NolagiTests-" + [guid]::NewGuid())
$build = Join-Path $root 'client'
New-Item -ItemType Directory -Path "$build\app" -Force | Out-Null
try {
    foreach ($file in 'src','app.manifest','build.ps1','bridge.ps1','nolagi.ico') {
        Copy-Item -LiteralPath "$repo\app\$file" -Destination "$build\app" -Recurse
    }
    foreach ($dir in 'data','recipes','engine') { Copy-Item -LiteralPath "$repo\$dir" -Destination $build -Recurse }
    & "$build\app\build.ps1" -Dev
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$build\app\obj-dev\nolagi-dev.exe"))
    function Assert-SettingResult($cmd, $ok, $json, $expected) {
        $message = ''
        $actual = [Pckit.SettingResult]::Confirmed($cmd, $ok, [Pckit.J]::Parse($json), [ref]$message)
        if ($actual -ne $expected) { throw "Unexpected outcome for $cmd $ok $json" }
        if ($ok -and !$actual -and !$message) { throw 'Missing explanation' }
    }
    Assert-SettingResult apply $true '{"status":"partial"}' $false
    Assert-SettingResult apply $true '{"status":"applied"}' $true
    Assert-SettingResult apply $false '{"status":"applied"}' $false
    Assert-SettingResult apply $true 'null' $false
    Assert-SettingResult undo $true '{"status":"applied","undoable":false}' $true
    Assert-SettingResult undo $true '{"status":"partial","undoable":true}' $false
    $sample = "C:\Users\SamplePerson\file $env:USERNAME $env:COMPUTERNAME"
    $clean = [Pckit.Telemetry]::CleanError($sample)
    if ($clean.Contains('SamplePerson') -or !$clean.EndsWith('[local] [local]')) { throw 'Redaction failed' }
    $cfg = [Pckit.Settings]::new()
    if (![Pckit.UpdateNotice]::ShouldNotify($cfg, '9.0.0', $true)) { throw 'Missing notification' }
    if ([Pckit.UpdateNotice]::ShouldNotify($cfg, '9.0.0', $false)) { throw 'Visible window' }
    foreach ($version in @('1.5.1', [Pckit.App]::Version, 'broken', '')) {
        if ([Pckit.UpdateNotice]::ShouldNotify($cfg, $version, $true)) { throw 'Old or bad release' }
    }
    $cfg.NotifiedVersion = '9.0.0'
    if ([Pckit.UpdateNotice]::ShouldNotify($cfg, '9.0.0', $true)) { throw 'Duplicate notice' }
    $cfg.NotifyUpdates = $false
    if ([Pckit.UpdateNotice]::ShouldNotify($cfg, '9.0.1', $true)) { throw 'Opt out' }
    $game = [Pckit.GameModeConfig]::new()
    [void]$game.Games.Add('cs2.exe')
    $game.Rules['chrome.exe'] = 'low'
    $game.Profiles['cs2.exe'] = [Pckit.Settings]::ParseRules([Pckit.J]::Parse('{"chrome.exe":"keep","steam.exe":"close","cs2.exe":"low","other.exe":"unknown"}'))
    if ($game.RuleFor('CS2.exe','chrome.exe') -ne 'keep' -or $game.RuleFor('dota2.exe','chrome.exe') -ne 'low') { throw 'Profile inheritance' }
    foreach ($exe in 'steam.exe','cs2.exe','other.exe','onedrive.exe') {
        if ($game.RuleFor('cs2.exe',$exe) -ne 'keep') {throw "Protected process $exe"}
    }
    $outcomes = [Collections.Generic.List[Collections.Generic.KeyValuePair[string,bool]]]::new()
    $outcomes.Add([Collections.Generic.KeyValuePair[string,bool]]::new('a',$true))
    1..35 | ForEach-Object { $cfg.RecordChanges('apply',$outcomes) }
    if ($cfg.Changes.Count -ne 30 -or [Pckit.J]::A($cfg.Changes[0],'rows').Count -ne 1) { throw 'History limit' }
    $testRun = [Pckit.FpsRun]::new()
    $testRun.FirstTick = 10; $testRun.LastTick = 20
    $samples = [Collections.Generic.List[Pckit.LoadSample]]::new()
    foreach ($tick in 0..20) {
        $sample = [Pckit.LoadSample]::new()
        $sample.Tick = $tick
        if ($tick -lt 10) { $sample.Cpu = 100 } else { $sample.Gpu = 98; $sample.AvailableGb = 0.5 }
        $samples.Add($sample)
    }
    $summary = [Pckit.LoadSample]::Describe($testRun, $samples)
    if ($summary -match 'ЦП|°C' -or $summary -notmatch 'GPU почти' -or $summary -notmatch 'меньше 1 ГБ') { throw 'Sensor summary' }
    $testRun.Interrupted = $true
    if ([Pckit.LoadSample]::Describe($testRun, $samples)) { throw 'Interrupted recording' }
    $stats = [Pckit.FrameTracker].GetMethod('Stats', [Reflection.BindingFlags]'NonPublic,Static')
    $frequency = [Diagnostics.Stopwatch]::Frequency
    $ticks = [long[]](0..6000 | ForEach-Object { [long]($_ * $frequency / 100) })
    $argsForStats = New-Object object[] 1
    $argsForStats[0] = $ticks
    $before = $stats.Invoke($null, $argsForStats)
    if ($before.Avg -ne 100 -or $before.Low1 -ne 100 -or $before.PerSecond.Count -ne 60 -or $before.PerSecond[0] -ne 100) { throw 'Steady timing' }
    $before.Game = 'Test'
    $before.Source = 'DXGI'
    $before.Baseline = $true
    $before.Settings = [string[]]@('power.plan')
    $ticks[6000] += $frequency / 10
    $after = $stats.Invoke($null, $argsForStats)
    if ($after.LongIntervals -ne 1 -or [math]::Round($after.MaxFrameMs) -ne 110) { throw 'Long interval' }
    $after.Game = 'test'
    $after.Source = 'DXGI'
    $after.At = $before.At.AddMinutes(5)
    $after.Avg = 120
    $after.Low1 = 70
    $file = Join-Path $root 'fps.json'
    [IO.File]::WriteAllText($file, '{"runs":[{"at":"2026-01-01T10:00:00","game":"test","avg":20}]}')
    $history = [Pckit.RunHistory]::Read($file)
    if ([Pckit.RunHistory]::Ready($history[0])) { throw 'Legacy comparison' }
    $history.Insert(0, $before)
    $history.Insert(0, $after)
    [Pckit.RunHistory]::Save($file, $history)
    $history = [Pckit.RunHistory]::Read($file)
    $reference = [Pckit.RunHistory]::Reference($after, $history)
    if (!$reference.Baseline -or $reference.Settings[0] -ne 'power.plan' -or $history.Count -ne 3) { throw 'Reference persistence' }
    if (![Pckit.RunHistory]::Summary($after, $reference).Contains('1% low снизился')) { throw 'Mixed result' }
    foreach ($pair in @(@('Game','different'),@('Source','D3D9'),@('Interrupted',$true),@('Seconds',30),@('Seconds',120),@('Frames',500))) {
        $key = $pair[0]
        $original = $after.$key
        $after.$key = $pair[1]
        if ($null -ne [Pckit.RunHistory]::Reference($after, $history)) { throw "Incompatible $key" }
        $after.$key = $original
    }
    $series = [Collections.Generic.List[Pckit.FpsRun]]::new()
    foreach ($i in 0..6) {
        $run = [Pckit.FpsRun]::new()
        $run.Game='Demo'; $run.Source='DXGI'; $run.Scene='Bench'; $run.At=$before.At.AddMinutes(-2*$i)
        $run.Avg=100; $run.Low1=80; $run.Frames=6000; $run.Seconds=60; $run.LongIntervals=2
        $run.Settings=[string[]]@()
        if ($i -lt 3 -or $i -eq 6) { $run.Settings=[string[]]@('x'); $run.Low1=70; $run.Avg=110 }
        $series.Add($run)
    }
    $result = [Pckit.SeriesAnalysis]::Analyze($series[0], $series)
    if (!$result.Regression -or $result.Previous.Count -ne 3 -or $result.Added[0] -ne 'x' -or $result.Pauses -ne 2) {throw 'Series comparison'}
    $series[1].Seconds=10; $series[1].Settings=[string[]]@('y')
    if ([Pckit.SeriesAnalysis]::Analyze($series[0], $series).Current.Count -ne 1) {throw 'Merged separate configurations'}
    $series[1].Seconds=60; $series[1].Settings=[string[]]@('x')
    $series[1].Low1=25
    $result = [Pckit.SeriesAnalysis]::Analyze($series[0], $series)
    if ($result.Regression -or !$result.Unstable -or $result.Low -ne 70) {throw 'Outlier'}
    $series[1].Scene='Other'
    if ([Pckit.SeriesAnalysis]::Analyze($series[0], $series).Compared) {throw 'Scene mixing'}
    $series[1].Scene='Bench'; $series[1].Seconds=90
    if ([Pckit.SeriesAnalysis]::Analyze($series[0], $series).Compared) {throw 'Duration mixing'}
    foreach ($pair in @(@('CS2 идёт рывками','fps'),@('Стало хуже','undo'),@('Как настроить профиль Dota 2','game'),@('Высокий пинг','network'),@('Проверка ПК','health'),@('','plan'),@('???','unknown'))) {
        if ([Pckit.Advisor]::Topic($pair[0]) -ne $pair[1]) { throw "Intent $($pair[0])" }
    }
    if ($null -ne [Pckit.Advisor]::FindRun($series, 'Фризы в CS2')) { throw 'Wrong game' }
    $series[2].Game='cs2.exe'
    if ([Pckit.Advisor]::FindRun($series, 'Просадки в КС 2').Game -ne 'cs2.exe') { throw 'Game alias' }
    if ($null -ne [Pckit.Advisor]::FindRun($series, 'FPS в mycs2.exe')) {throw 'Unrelated game'}
    if ([Pckit.Advisor]::FindRun($series, 'FPS в CS2.EXE?').Game -ne 'cs2.exe') {throw 'Explicit game'}
    $track = [Pckit.FrameTracker]::new()
    $private = [Reflection.BindingFlags]'NonPublic,Instance'
    $track.GetType().GetField('recording',$private).SetValue($track,$true)
    $focus = $track.GetType().GetMethod('TrackFocus',$private)
    $active = $track.GetType().GetMethod('WasForeground',$private)
    $focus.Invoke($track, @([uint32]42, 'test'))
    $during = [Diagnostics.Stopwatch]::GetTimestamp()
    Start-Sleep -Milliseconds 2
    $focus.Invoke($track, @([uint32]0, ''))
    $outside = [Diagnostics.Stopwatch]::GetTimestamp()
    if (!$active.Invoke($track, @([uint32]42, $during)) -or $active.Invoke($track, @([uint32]42, $outside))) { throw 'Delayed focus events' }
    $track.EndRecording() | Out-Null
    Write-Host 'FPS timing, history and comparison passed'
    Add-Type -AssemblyName PresentationFramework
    $application=[Windows.Application]::new()
    $application.Resources=[Pckit.App]::Theme($true)
    $window=[Pckit.MainWindow]::new($true)
    # как в программе: продолжения async-экранов идут в очередь окна, а не в чужой поток
    [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($window.Dispatcher))
    $flags=[Reflection.BindingFlags]'Instance,NonPublic'
    function Invoke-PreviewMethod($name,[object[]]$values=@()){ $window.GetType().GetMethod($name,$flags).Invoke($window,$values) }
    $rows=[Pckit.J]::A([Pckit.J]::Parse('{"actions":[{"id":"A","title":"A","risk":"low","status":"partial","recommended":true,"group":"Test"},{"id":"B","title":"B","status":"notfit","undoable":true,"group":"Test"}]}'),'actions')
    $values=New-Object object[] 1
    $values[0]=$rows
    Invoke-PreviewMethod BuildItems $values
    Invoke-PreviewMethod BuildShell
    Invoke-PreviewMethod ShowSettings
    if($application.Resources['Bg'].Color.ToString() -ne '#FF10151D'){throw 'Dark theme'}
    $window.Content.Measure([Windows.Size]::new(900,600))
    $overlay = Invoke-PreviewMethod ShowOverlay @('Применение')
    $detail = 'Настройки не применены. Windows не подтвердила точку восстановления. Проверьте защиту системы.'
    $overlay.Done("Ошибка: $detail", [Collections.Generic.List[Tuple[bool,string,string]]]::new(), $null)
    $overlay.Body.Measure([Windows.Size]::new(468,600))
    $errorText = $overlay.Body.Children[4].Content.Children[0]
    if ($errorText.Text -ne $detail -or $errorText.DesiredSize.Height -lt 28 -or $overlay.Bar.Visibility -ne 'Collapsed') { throw 'Truncated error' }
    Invoke-PreviewMethod CloseOverlay
    $items=$window.GetType().GetField('items',$flags).GetValue($window)
    # то, что можно вернуть, видно всегда, даже если настройка этому ПК уже не подходит
    function Get-Names($el) {
        if ($el -is [Windows.DependencyObject]) { [Windows.Automation.AutomationProperties]::GetName($el) }
        if ($el -is [Windows.DependencyObject]) { foreach ($c in [Windows.LogicalTreeHelper]::GetChildren($el)) { Get-Names $c } }
    }
    $window.GetType().GetField('optAll',$flags).SetValue($window,$true)
    foreach ($case in @(@('',@('Подробнее: A','Подробнее: B','Вернуть: B')), @('Частично',@('Подробнее: A')))) {
      $window.GetType().GetField('optFilter',$flags).SetValue($window,$case[0])
      Invoke-PreviewMethod ShowSettings
      $names = @(Get-Names $window.GetType().GetField('optList',$flags).GetValue($window) | Where-Object { $_ -like 'Подробнее:*' -or $_ -like 'Вернуть:*' } | Sort-Object)
      if (($names -join '|') -ne (($case[1] | Sort-Object) -join '|')) { throw "Filter $($case[0]): $($names -join '|')" }
    }
    $run=[Pckit.FpsRun]::new()
    $run.Game='test';$run.Avg=120;$run.Low1=80;$run.At=Get-Date;$run.Frames=6000;$run.Seconds=60;$run.Source='DXGI'
    $card=Invoke-PreviewMethod AnyResultCard @($run,$null)
    $card.Measure([Windows.Size]::new(600,600))
    Write-Output "WPF cards and filters OK. Result height $($card.DesiredSize.Height)"
    Invoke-PreviewMethod ShowUndo
    Invoke-PreviewMethod ShowGameMode
    $window.Content.Measure([Windows.Size]::new(900,600))
    $fake=[Pckit.J]::Parse('{"version":"9.0.0","notes":"Preview"}')
    $values[0]=$fake
    Invoke-PreviewMethod ShowUpdateBanner $values
    $window.Content.Measure([Windows.Size]::new(900,600))
    $window.Content.Arrange([Windows.Rect]::new(0,0,900,600))
    if($window.GetType().GetField('bannerHost',$flags).GetValue($window).Children.Count -ne 1){throw 'Update banner'}
    Write-Output 'Game profiles, undo, update banner OK'

    $window.GetType().GetField('navAdvisor',$flags).GetValue($window).IsChecked=$true
    $records=[Collections.Generic.List[Pckit.FpsRun]]::new()
    $records.Add($run)
    $run.Settings=[string[]]@()
    $values[0]=$records
    $panel=Invoke-PreviewMethod AnalysisCard $values
    $panel.Measure([Windows.Size]::new(600,600))
    if($panel.DesiredSize.Height -lt 100){throw 'Series UI'}
    foreach($query in 'CS2 идёт рывками','Как откатить','Уведомления','Какая погода',''){
     $body=[Windows.Controls.StackPanel]::new()
     Invoke-PreviewMethod AnswerQuestion @($body,$query)
     if($body.Children.Count -lt 1){throw 'No answer'}
    }
    Write-Output 'Advisor + series UI OK'
    # Exercise the compiled client -> PowerShell -> JSON path with a disposable undo journal.
    # именно то, что зашито в exe, а не весь репозиторий
    [Threading.SynchronizationContext]::SetSynchronizationContext($null)
    [Pckit.Payload]::Root = "$build\app\obj\payload"
    $priorData = $env:ProgramData
    try {
        $env:ProgramData = Join-Path $root 'ProgramData'
        $state = [Pckit.Bridge]::Run('state', $null, $null).GetAwaiter().GetResult()
        $actions = [Pckit.J]::A($state,'actions')
        $ids = @($actions | ForEach-Object { $_['id'] } | Sort-Object -Unique)
        if (!$actions.Count -or $ids.Count -ne $actions.Count) { throw 'Missing or duplicate settings' }
        foreach ($row in $actions) {
            if (!$row['id'] -or !$row['status']) { throw 'Incomplete action' }
        }
        $one = [Pckit.Bridge]::Run('state', [string[]]@($ids[0]), $null).GetAwaiter().GetResult()
        $filtered = [Pckit.J]::A($one,'actions')
        if ($filtered.Count -ne 1 -or $filtered[0]['id'] -ne $ids[0]) { throw 'Action filter' }
        Write-Host "Client bridge OK ($($ids.Count) settings)"
    } finally { $env:ProgramData = $priorData }
    Write-Host 'Client telemetry tests passed'
}
finally {
    if ((Split-Path $root -Leaf) -match '^NolagiTests-[a-f0-9-]{36}$') {
        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    }
}
