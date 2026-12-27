<#
.SYNOPSIS
    Единый шлюз проверки AdaptiveGame: сборка, тесты, demo, HTTP smoke.

.DESCRIPTION
    Скрипт запускает все проверки, которые должны быть зелёными перед сдачей
    лабораторной, и печатает итоговую таблицу. Возвращает код выхода 1, если
    хотя бы одна проверка провалилась.

    Проверки:
      1. dotnet build GameEngine.sln                       (0 warnings, 0 errors)
      2. dotnet test по каждому тестовому проекту из tests/
      3. dotnet run GameEngine.Demo (без аргументов)
      4. dotnet run GameEngine.Demo по каждому games/*.game
      5. HTTP smoke: health -> state -> command -> tick -> snapshot -> stop

    Шаг 1 — блокирующий контроль SOLID: любое предупреждение сборки и любая
    диагностика анализатора GE0001..GE0004 делают проверку проваленной, потому
    что правила включены как error (.editorconfig). Исключение — явный флаг
    -AllowWarnings.

.PARAMETER SkipHttp
    Не поднимать Kestrel (например, если порт занят или запрещён firewall).

.PARAMETER AllowWarnings
    Разрешить предупреждения сборки: шаг `dotnet build` считается успешным при
    ExitCode = 0 даже при warnCount > 0 и диагностиках GE. По умолчанию выключен.

.PARAMETER Port
    Порт для HTTP smoke. По умолчанию 5199.

.PARAMETER Configuration
    Конфигурация сборки. По умолчанию Debug.

.EXAMPLE
    pwsh -File AdaptiveGame\tools\verify.ps1
    pwsh -File AdaptiveGame\tools\verify.ps1 -SkipHttp
    pwsh -File AdaptiveGame\tools\verify.ps1 -AllowWarnings
#>
[CmdletBinding()]
param(
    [switch]$SkipHttp,
    [switch]$AllowWarnings,
    [int]$Port = 5199,
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$script:results = [System.Collections.Generic.List[object]]::new()

function Add-Result {
    param([string]$Name, [bool]$Ok, [string]$Detail = '')
    $script:results.Add([pscustomobject]@{ Проверка = $Name; Статус = $(if ($Ok) { 'OK' } else { 'FAIL' }); Детали = $Detail })
    $color = if ($Ok) { 'Green' } else { 'Red' }
    Write-Host ("[{0}] {1} {2}" -f $(if ($Ok) { ' OK ' } else { 'FAIL' }), $Name, $Detail) -ForegroundColor $color
}

function Invoke-Dotnet {
    param([string[]]$Arguments, [string]$WorkingDirectory)
    $output = & dotnet @Arguments 2>&1
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = ($output -join "`n") }
}

# Корень репозитория: каталог с GameEngine.sln, найденный подъёмом от скрипта.
$repoRoot = $PSScriptRoot
while ($repoRoot -and -not (Test-Path (Join-Path $repoRoot 'GameEngine.sln'))) {
    $parent = Split-Path $repoRoot -Parent
    if ($parent -eq $repoRoot) { throw 'Не найден GameEngine.sln выше каталога tools/.' }
    $repoRoot = $parent
}

Write-Host "AdaptiveGame verification" -ForegroundColor Cyan
Write-Host "Репозиторий: $repoRoot"
Write-Host ("Конфигурация: {0}; HTTP smoke: {1}" -f $Configuration, $(if ($SkipHttp) { 'выключен' } else { "порт $Port" }))
Write-Host ("Предупреждения сборки: {0}" -f $(if ($AllowWarnings) { 'разрешены (-AllowWarnings)' } else { 'запрещены (блокирующий SOLID-контроль)' }))
Write-Host ''

$sln = Join-Path $repoRoot 'GameEngine.sln'

# --- 1. Сборка -------------------------------------------------------------
Write-Host '--- 1/5 dotnet build ---' -ForegroundColor Cyan
$build = Invoke-Dotnet -Arguments @('build', $sln, '-c', $Configuration, '--nologo', '-v', 'minimal') -WorkingDirectory $repoRoot
$warnCount = ([regex]::Matches($build.Output, '(?m)^\s*\S+\([^)]*\):\s*warning|(?m)^\s*warning\s')).Count

# Диагностики SOLID-анализатора (GE0001..GE0004) ищутся по коду, а не по слову
# warning: после переключения на severity = error они приходят как error, и
# шлюз обязан падать в обоих случаях.
$geDiagnostics = @([regex]::Matches($build.Output, 'GE\d{4}'))

$buildProblems = [System.Collections.Generic.List[string]]::new()
if ($build.ExitCode -ne 0) {
    $buildProblems.Add("exit=$($build.ExitCode)")
}
if (-not $AllowWarnings) {
    if ($warnCount -gt 0) {
        $buildProblems.Add("предупреждений в выводе: $warnCount (разрешены только с -AllowWarnings)")
    }
    if ($geDiagnostics.Count -gt 0) {
        $buildProblems.Add("диагностик SOLID-анализатора GE: $($geDiagnostics.Count) — нарушение правил ядра")
    }
}

$buildOk = $buildProblems.Count -eq 0
$buildDetail = "exit=$($build.ExitCode); предупреждений в выводе: $warnCount; диагностик GE: $($geDiagnostics.Count)"
if ($buildOk) {
    Add-Result -Name 'dotnet build' -Ok $true -Detail $buildDetail
}
else {
    Add-Result -Name 'dotnet build' -Ok $false -Detail ($buildDetail + '; ' + ($buildProblems -join '; '))
    $build.Output -split "`n" | Select-Object -Last 40 | ForEach-Object { Write-Host $_ }
}

# --- 2. Тесты --------------------------------------------------------------
Write-Host ''
Write-Host '--- 2/5 dotnet test ---' -ForegroundColor Cyan
$testProjects = @(Get-ChildItem -Path (Join-Path $repoRoot 'tests') -Filter '*.csproj' -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | Sort-Object FullName)
if ($testProjects.Count -eq 0) {
    Add-Result -Name 'dotnet test' -Ok $false -Detail 'не найдено ни одного тестового проекта в tests/'
}
foreach ($project in $testProjects) {
    $name = [IO.Path]::GetFileNameWithoutExtension($project.Name)
    $test = Invoke-Dotnet -Arguments @('test', $project.FullName, '-c', $Configuration, '--nologo', '-v', 'quiet') -WorkingDirectory $repoRoot
    $passed = ([regex]::Match($test.Output, 'Пройден\S*\s*:\s*не пройдено\s+(\d+),\s*пройдено\s+(\d+),\s*пропущено\s+(\d+),\s*всего\s+(\d+)'))
    if (-not $passed.Success) {
        $passed = ([regex]::Match($test.Output, 'Пройден\S*\s*:\s*провалено\s+(\d+),\s*пройдено\s+(\d+),\s*пропущено\s+(\d+),\s*всего\s+(\d+)'))
    }
    if (-not $passed.Success) {
        $passed = ([regex]::Match($test.Output, 'Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)'))
    }
    $detail = if ($passed.Success) {
        "провалено=$($passed.Groups[1].Value), пройдено=$($passed.Groups[2].Value), пропущено=$($passed.Groups[3].Value), всего=$($passed.Groups[4].Value)"
    } else { "exit=$($test.ExitCode) (итог не распознан)" }
    if (-not $passed.Success) { $test.Output -split "`n" | Where-Object { $_ -match 'тест|Test|Пройден|Passed' } | Select-Object -Last 6 | ForEach-Object { Write-Host "    $_" } }
    $ok = $test.ExitCode -eq 0
    Add-Result -Name "dotnet test $name" -Ok $ok -Detail $detail
    if (-not $ok) { $test.Output -split "`n" | Select-Object -Last 25 | ForEach-Object { Write-Host $_ } }
}

# --- 3. Demo ---------------------------------------------------------------
Write-Host ''
Write-Host '--- 3/5 demo (две игры, один ключ Movement) ---' -ForegroundColor Cyan
$demoProject = Join-Path $repoRoot 'src\GameEngine.Demo\GameEngine.Demo.csproj'
$demo = Invoke-Dotnet -Arguments @('run', '--project', $demoProject, '-c', $Configuration, '--no-build') -WorkingDirectory $repoRoot
$demoOk = $demo.ExitCode -eq 0 -and $demo.Output -match 'Movement'
Add-Result -Name 'demo (без аргументов)' -Ok $demoOk -Detail "exit=$($demo.ExitCode)"
if (-not $demoOk) { $demo.Output -split "`n" | Select-Object -Last 25 | ForEach-Object { Write-Host $_ } }

# --- 4. Demo по каждому .game ---------------------------------------------
Write-Host ''
Write-Host '--- 4/5 demo по файлам игр ---' -ForegroundColor Cyan
$gameFiles = @(Get-ChildItem -Path (Join-Path $repoRoot 'games') -Filter '*.game' -ErrorAction SilentlyContinue | Sort-Object Name)
if ($gameFiles.Count -eq 0) {
    Add-Result -Name 'demo --file (games/*.game)' -Ok $false -Detail 'не найдено ни одного .game файла'
}
foreach ($game in $gameFiles) {
    $run = Invoke-Dotnet -Arguments @('run', '--project', $demoProject, '-c', $Configuration, '--no-build', '--', 'run', '--file', $game.FullName) -WorkingDirectory $repoRoot
    Add-Result -Name "demo --file $($game.Name)" -Ok ($run.ExitCode -eq 0) -Detail "exit=$($run.ExitCode)"
    if ($run.ExitCode -ne 0) { $run.Output -split "`n" | Select-Object -Last 20 | ForEach-Object { Write-Host $_ } }
}

# --- 5. HTTP smoke ---------------------------------------------------------
Write-Host ''
Write-Host '--- 5/5 HTTP smoke ---' -ForegroundColor Cyan
if ($SkipHttp) {
    Add-Result -Name 'http smoke' -Ok $true -Detail 'пропущен по -SkipHttp'
}
else {
    $httpProject = Join-Path $repoRoot 'src\GameEngine.Http\GameEngine.Http.csproj'
    $game = Join-Path $repoRoot 'games\starships.game'
    $base = "http://127.0.0.1:$Port"
    $logFile = Join-Path ([IO.Path]::GetTempPath()) "adaptivegame-http-$Port.log"
    $proc = $null
    try {
        # Start-Process не экранирует аргументы сам: путь с пробелами ломает запуск,
        # поэтому строка аргументов собирается с явными кавычками.
        $argLine = "run --project `"$httpProject`" -c $Configuration --no-build -- --file `"$game`" --urls $base"
        $proc = Start-Process -FilePath 'dotnet' `
            -ArgumentList $argLine `
            -PassThru -RedirectStandardOutput $logFile -RedirectStandardError "$logFile.err" -WindowStyle Hidden

        $ready = $false
        $deadline = (Get-Date).AddSeconds(45)
        while (-not $ready -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 700
            try {
                $null = Invoke-RestMethod -Uri "$base/api/health" -TimeoutSec 3
                $ready = $true
            }
            catch { }
        }
        if (-not $ready) { throw "хост не поднялся за 45 секунд; см. $logFile" }

        $state1 = Invoke-RestMethod -Uri "$base/api/state" -TimeoutSec 5
        $envelope = @{
            key            = 'Movement'
            arguments      = @{ objectId = 'ship-1'; delta = @{ x = 2; y = 1 } }
            idempotencyKey = "verify-http-$([Guid]::NewGuid().ToString('N'))"
        } | ConvertTo-Json -Depth 6
        $enqueued = Invoke-RestMethod -Uri "$base/api/commands" -Method Post -Body $envelope -ContentType 'application/json' -TimeoutSec 5

        # Тик и чтение состояния могут разойтись по времени; допускаем несколько
        # попыток, чтобы отличить реальную ошибку от гонки запросов.
        $state2 = $state1
        $tickResponse = $null
        foreach ($attempt in 1..3) {
            $tickResponse = Invoke-RestMethod -Uri "$base/api/tick" -Method Post -TimeoutSec 5
            $state2 = Invoke-RestMethod -Uri "$base/api/state" -TimeoutSec 5
            if ([int]$state2.tick -gt [int]$state1.tick) { break }
            Start-Sleep -Milliseconds 300
        }

        $snapshot = Invoke-RestMethod -Uri "$base/api/snapshot" -TimeoutSec 5
        $null = Invoke-RestMethod -Uri "$base/api/stop" -Method Post -TimeoutSec 5

        $tickGrew = ([int]$state2.tick -gt [int]$state1.tick)
        $hasObjects = ($null -ne $state2.objects) -and (@($state2.objects).Count -gt 0)
        $ok = $tickGrew -and $hasObjects -and ($null -ne $snapshot)
        $detail = "tick $($state1.tick)->$($state2.tick); объектов=$(@($state2.objects).Count); " +
            "enqueue=$($enqueued.status); commandExecuted=$($tickResponse.commandExecuted); error=$($tickResponse.error)"
        Add-Result -Name 'http smoke' -Ok $ok -Detail $detail
        if (-not $ok) { $tickResponse | ConvertTo-Json -Depth 5 | Write-Host }
    }
    catch {
        Add-Result -Name 'http smoke' -Ok $false -Detail $_.Exception.Message
        if (Test-Path $logFile) { Get-Content $logFile -Tail 20 | ForEach-Object { Write-Host $_ } }
    }
    finally {
        if ($proc -and -not $proc.HasExited) {
            try { $proc.Kill() } catch { }
        }
    }
}

# --- Итог ------------------------------------------------------------------
Write-Host ''
Write-Host '=== ИТОГ ===' -ForegroundColor Cyan
$script:results | Format-Table -AutoSize
$failed = @($script:results | Where-Object { $_.Статус -eq 'FAIL' })
if ($failed.Count -gt 0) {
    Write-Host "ПРОВАЛЕНО проверок: $($failed.Count)" -ForegroundColor Red
    exit 1
}
Write-Host "Все проверки пройдены: $($script:results.Count)" -ForegroundColor Green
exit 0
